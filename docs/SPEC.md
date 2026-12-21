# ORB Bot: build spec for Claude Code

Version 1.0 · 21 Dec 2026

A personal bot that watches NIFTY 50 and SENSEX, applies the owner's opening range breakout (ORB) rules exactly, alerts on setups and exits, journals everything, backtests the same rules, and can later place orders. It must not depend on any one broker.

---

## 0. How to use this spec (instructions for Claude Code)

1. Read this whole file before writing code.
2. Save this file in the repo as `docs/SPEC.md`.
3. Create `CLAUDE.md` at the repo root with the content in Appendix A.
4. Work phase by phase (Section 11). Use one branch and one PR per phase. Don't start a phase until the previous phase's acceptance criteria pass.
5. Section 3 is the owner's trading system. Implement it exactly. Never change a rule, a default or an edge-case behaviour without asking.
6. Where this spec leaves something open, use the defaults in Section 13 and note the choice in the PR description. Ask only when a choice would change trading behaviour.

---

## 1. Goal and scope

Build a .NET 10 service that:

- watches NIFTY 50 and SENSEX on every trading day,
- applies the rules in Section 3 to closed candles,
- sends an alert when a setup completes (option to buy, entry, SL, T1, T2, T3), and again when the stop, a target or the time exit is hit,
- logs every range, signal, skip, trade and error to a journal,
- backtests the same rules with the same engine on historical candles,
- later, only when the owner asks (Phase 5), places and manages orders.

**Broker independence is a core requirement.** The strategy, backtester, journal and notifications must not know which broker supplies data or takes orders. Every broker is an adapter behind interfaces, and data and orders may come from different brokers (for example data from Fyers and orders through Dhan). Replacing or adding a broker must not require changes to the core.

**Out of scope:** discretionary judgment, other strategies (design for them, don't build them), multiple accounts, a web UI or mobile app.

---

## 2. Non-negotiables

- **No real orders** unless `Execution:Mode` is `Live` **and** the environment variable `ORBBOT_ENABLE_LIVE_ORDERS=true`. The default mode is alerts only.
- **No broker leakage:** no broker SDK, broker symbol format, broker ID or broker-specific enum outside an adapter project.
- **Deterministic engines:** the same candles and settings always give the same decisions, live or in a backtest.
- **Time:** all times are IST (`Asia/Kolkata`). Read "now" only through .NET `TimeProvider`, never `DateTime.Now`.
- **No guessing:** if a candle is late, missing or invalid, skip that evaluation, journal it and alert. Never fill gaps.
- **Secrets:** never log, commit or send API keys, access tokens or bot tokens.
- **Login:** never store broker passwords. The daily broker login stays a manual 2FA step done by the owner.

---

## 3. Strategy rules

These are the owner's rules. Values in `[brackets]` are defaults that live in config (Section 9).

### 3.1 Instruments

- **Underlyings:** NIFTY 50 (NSE) and SENSEX (BSE).
- **Chart:** signals, stops and targets are read on the index itself (spot), never on the option chart.
- **Trade:** buy a CE on an upside break, buy a PE on a downside break. No spreads, no option selling.
- **Strike:** `[1]` strike in the money. For a CE, ITM-1 is the highest listed strike strictly below the index level at entry. For a PE, it is the lowest listed strike strictly above it. ITM-2 is one more listed strike deeper, and so on.
- **Expiry:** the nearest weekly expiry listed for the underlying on the trade date `[NearestWeekly]`.
- Take strikes, expiries, lot sizes and tick sizes from the instrument catalog. Never hardcode them or the expiry weekday; exchanges change them.

### 3.2 Opening range

- The range is the 09:15–09:30 15-minute candle of the index.
- **H** = its high, **L** = its low, **M** = (H + L) / 2.
- The range is fixed once the 09:30 candle closes.
- Keep exact decimal values for every comparison. Round only for display.

### 3.3 Entry signal

Definitions, on closed candles only:

- **above:** close > H
- **below:** close < L
- **inside:** L ≤ close ≤ H (a close exactly at H or L is inside)

An **upside signal** completes at the first of:

- **(a)** the second of two consecutive 5-min candles that both close above H, or
- **(b)** a 15-min candle that closes above H.

A **downside signal** is the mirror image, using closes below L.

Counting:

- A 5-min close that is not above H resets the upside count to 0. A 5-min close that is not below L resets the downside count to 0. In plain words: a close back inside the range cancels that attempt, and a fresh signal has to form.
- The first 5-min candle considered is 09:30–09:35. The first 15-min candle considered is 09:30–09:45. So the earliest entries are 09:40 through (a) and 09:45 through (b).
- At a shared close time (for example 09:45), evaluate the 5-min candle first, then the 15-min candle. If both complete a signal there, it is one signal; record both reasons.

Entry:

- **Entry level** = the close of the candle that completed the signal. **Entry time** = that candle's close time.
- **Entry window:** a signal counts only if its completing candle closes at or before `[14:00]`. Later signals are ignored.

### 3.4 Skip filter

- **R** = |entry − M|.
- Skip the signal if R is more than `[0.4]`% of the entry level. A skipped signal sends **no alert** but is journaled with the reason.
- After a skip, that direction re-arms only after a 5-min close back inside the range. Then a fresh signal can form until the entry window ends `[RearmAfterCloseInside]`.

### 3.5 Levels

- **SL** = M.
- **T1, T2, T3** = entry ± 1R, 2R, 3R in the trade's direction (+ for a CE, − for a PE). Multiples: `[1, 2, 3]`.

### 3.6 Exits

Exits are checked on every price update of the index, not on candle closes.

- **Stop:** exit as soon as the index trades at or beyond M. For a CE that is price ≤ M; for a PE, price ≥ M. Don't wait for a candle close.
- **Target, default mode `[BookAtT1]`:** exit the whole position as soon as the index trades at or beyond T1.
- **Optional mode `Runners`** (off by default, needs 2 or more lots): exit half the lots (rounded down) at T1 and move the stop to entry. When T2 trades, move the stop to T1. Exit the rest at T3, at the moved stop or at the time exit.
- **Time exit:** anything still open at `[15:15]` is exited.
- Record the exit as the index level and time that triggered it, plus the option LTP at that moment.

### 3.7 Daily limits

- At most `[1]` trade a day across NIFTY and SENSEX combined. The two move almost together, so trading both would double the same bet.
- The first index to complete a signal wins; the other is ignored for the rest of the day.
- If both complete a signal on the same candle close, take `[NIFTY]`.
- Any exit ends the day: no reverse trade and no second attempt.
- If no signal completes by the entry cutoff, send "no trade today" once and stop watching.
- Don't run on weekends, exchange holidays or special sessions (for example Muhurat trading). Use the trading calendar (Section 5.4).

### 3.8 Premium estimates (for alerts only)

- When a signal completes, fetch the option's LTP and, if the provider has it, its delta. Otherwise use `[0.65]`.
- Estimated premium at index level X:
  - CE: LTP + delta × (X − entry)
  - PE: LTP + |delta| × (entry − X)
- Label estimates as approximate. Never use them for exit decisions; exits are index-based.

### 3.9 MCX crude evening variant (Phase 6, off by default)

- **Underlying:** MCX crude oil futures, front month. Signals are read on the futures chart. Trade crude options: `[1]` strike ITM, nearest expiry.
- **Range:** the `[17:00–17:15]` 15-min candle. MCX opens at 09:00, so the evening has no natural opening candle and this one stands in.
- Same signal, skip, level and exit rules as above.
- **Entry window** ends `[22:00]`. **Time exit** `[23:00]`.
- **News blackout:** no entries from `[15]` minutes before to `[15]` minutes after the weekly US crude inventory report. It comes out on Wednesdays, around `[21:00]` IST while the US is on standard time (November to March) and 20:00 IST during US daylight saving time. Keep the time in config and verify it.
- Crude has its own budget of `[1]` trade per evening, separate from the index budget.

---

## 4. Architecture

### 4.1 Principles

- **Ports and adapters.** The core defines interfaces ("ports"). Adapters implement them for a specific broker or service.
- **Dependency rule:** `Core` ← `Application` ← adapters and hosts. `Core` references only the .NET base class library.
- **Capabilities, not brands.** The application asks for roles: market data, instrument catalog, broker session, order execution, notifications. Config picks an adapter for each role, and different roles may use different brokers.
- **Canonical model.** Core types describe instruments in exchange terms (exchange, underlying, kind, expiry, strike, right). Each adapter maps canonical instruments to its own symbols or IDs internally, using its own instrument master.
- **Small, optional ports.** No adapter is forced to implement what it can't support. For example, streaming prices is a separate optional port.

### 4.2 Solution layout

```
OrbBot.sln
src/
  OrbBot.Core/                    Domain types, strategy engine, exit rules, ports. BCL only.
  OrbBot.Application/             Use cases: live session orchestration, trade monitor,
                                  backtest runner, alert composer, journal service.
  OrbBot.Infrastructure/          SQLite journal, trading calendar, config validation,
                                  rate-limit helpers, console notifier, kill switch, keep-awake.
  OrbBot.Adapters.Fyers/          Market data, instrument catalog, broker session (Fyers API v3).
  OrbBot.Adapters.Dhan/           Order execution and its instrument mapping (Phase 5).
  OrbBot.Adapters.Paper/          Simulated order execution (Phase 4).
  OrbBot.Adapters.Csv/            Replays candles from CSV files (backtests and replay tests).
  OrbBot.Notifications.Telegram/  Telegram notifier and command listener.
  OrbBot.Worker/                  Generic Host for live mode (BackgroundService).
  OrbBot.Cli/                     Commands: backtest, download, replay, login, check-config.
tests/
  OrbBot.Core.Tests/
  OrbBot.Application.Tests/
  OrbBot.Infrastructure.Tests/
  OrbBot.Adapters.ContractTests/  Shared test suites every adapter must pass.
  OrbBot.Adapters.Fyers.Tests/    Mapping and parsing tests against recorded responses.
config/   holiday calendars, example appsettings
data/     (git-ignored) downloaded candles, instrument files, journal
reports/  (git-ignored) backtest output
docs/     SPEC.md, decision records, adapter notes
```

### 4.3 Core types (sketch; adjust names as needed)

- `Exchange` (NSE, BSE, MCX) and `Segment` (Cash/Index, Derivatives).
- `Underlying`: code (`NIFTY`, `SENSEX`, `CRUDEOIL`), exchange, kind of signal instrument (index or futures).
- `InstrumentRef`: underlying, kind (Index, Future, Option), expiry?, strike?, right? (CE/PE). This is the canonical key used everywhere in the core.
- `Contract`: an `InstrumentRef` plus lot size and tick size.
- `Candle`: instrument, interval, start (IST), open, high, low, close, volume?. `CloseTime` = start + interval. Immutable record; prices are `decimal`.
- `Quote`: instrument, LTP, time, delta?.
- `OpeningRange`: H, L, M, width.
- `Signal`: underlying, direction, completed-at, entry level, trigger reasons, R, levels.
- `TradePlan`: signal, option contract, lots, premium estimates.
- `TradeState`: open or exited, exit reason (Stop, T1, T2, T3, Time, KillSwitch, Manual), exit level and time, result in R.
- `DayState`: ranges, per-direction counts and arming, trades used, status.
- `OrbSettings`: every Section 3 parameter, validated at startup.

Pure engines (no clocks, no I/O):

- `OrbSignalEngine.OnCandleClosed(DayState, Candle)` returns the new state and a decision (none, signal, skipped).
- `RiskFilter.Evaluate(Signal, OrbSettings)` returns accept or skip with a reason.
- `ExitEngine.OnPrice(TradeState, price, time)` returns the new state and an exit decision, if any.
- `StrikeSelector.Select(direction, indexLevel, strikes, itmDepth)` returns the strike.

### 4.4 Ports

```csharp
/// <summary>Candles and quotes for canonical instruments.
/// Adapters own symbol mapping, rate limiting and retries.</summary>
public interface IMarketDataProvider
{
    Task<IReadOnlyList<Candle>> GetCandlesAsync(InstrumentRef instrument, CandleInterval interval,
        DateTimeOffset fromInclusive, DateTimeOffset toExclusive, CancellationToken ct);
    Task<Quote> GetQuoteAsync(InstrumentRef instrument, CancellationToken ct);
}

/// <summary>Optional: streaming prices where the broker supports them.
/// Without it, the app polls GetQuoteAsync.</summary>
public interface IPriceStream
{
    IAsyncEnumerable<Quote> SubscribeAsync(IReadOnlyCollection<InstrumentRef> instruments, CancellationToken ct);
}

/// <summary>Listed contracts: expiries, strikes, lot sizes and tick sizes.</summary>
public interface IInstrumentCatalog
{
    Task<DateOnly> GetNearestExpiryAsync(Underlying underlying, DateOnly tradeDate, CancellationToken ct);
    Task<IReadOnlyList<decimal>> GetStrikesAsync(Underlying underlying, DateOnly expiry, CancellationToken ct);
    Task<Contract> GetContractAsync(InstrumentRef instrument, CancellationToken ct);
}

/// <summary>Daily broker login state. Login itself is a manual 2FA step.</summary>
public interface IBrokerSession
{
    string ProviderName { get; }
    Task<SessionStatus> GetStatusAsync(CancellationToken ct);   // Ready | NeedsLogin(loginUrl) | Error
    Task<SessionStatus> CompleteLoginAsync(string callbackPayload, CancellationToken ct); // redirect URL, auth code or token
}

/// <summary>Places and tracks orders. Implementations live in adapter projects (paper, brokers).</summary>
public interface IOrderExecutor
{
    Task<OrderResult> PlaceAsync(OrderRequest request, CancellationToken ct);   // idempotent on request.ClientOrderId
    Task<OrderResult> CancelAsync(string brokerOrderId, CancellationToken ct);
    Task<IReadOnlyList<Position>> GetOpenPositionsAsync(CancellationToken ct);
}

public interface INotifier        { Task SendAsync(Notification message, CancellationToken ct); }
public interface ICommandSource   { IAsyncEnumerable<UserCommand> ReadAsync(CancellationToken ct); }
public interface ITradingCalendar { bool IsTradingDay(Exchange exchange, DateOnly date); }
public interface ITradeJournal    { /* days, ranges, signals, skips, trades, orders, events */ }
```

`OrderRequest` is canonical: contract, side (Buy or Sell), quantity in lots, order type (Market or Limit), limit price, product (Intraday), `ClientOrderId`. Adapters map these to broker values.

### 4.5 First adapters

- **Fyers** (market data, instrument catalog, broker session). Use the official Fyers C# SDK (NuGet `fyers-api-v3`, targets .NET 8 and .NET Standard 2.0, so it runs on .NET 10) or plain REST. Everything Fyers-specific stays here: symbol format, symbol master files, the auth flow and access token, and rate limits. At the time of writing, the free plan allows 5 data calls a second, 50 a minute and 5,000 a day; intraday history requests cover at most 100 days each; going over the per-minute limit more than three times in a day blocks API access for the rest of that day. Verify these against the current Fyers docs, and enforce them with `System.Threading.RateLimiting` with headroom (for example 40 calls a minute).
- **Login flow:** the session adapter produces the login URL. Support two ways to finish it:
  - on the PC: the worker opens the browser and catches the redirect on a local `127.0.0.1` listener;
  - from the phone: the owner opens the link from Telegram, then sends the redirected URL back with `/login <url>`, and the adapter extracts the code.
  Store the day's access token with the .NET Data Protection API, never in plain text.
- **Paper** (Phase 4): simulated fills at the option LTP plus configurable slippage.
- **Dhan** (Phase 5): order execution, built from the official DhanHQ API docs.
- **Csv:** replays candles for backtests and replay tests.
- **Telegram and Console:** notifications. Telegram also provides commands.

When data and orders come from different brokers, each adapter resolves the canonical contract with its own instrument master. If the executor can't map a contract, refuse the order and alert.

### 4.6 Adding a broker

1. Create `OrbBot.Adapters.<Broker>`.
2. Implement the ports the broker supports (any subset).
3. Map canonical instruments, order types and products inside the adapter.
4. Pass the shared suites in `OrbBot.Adapters.ContractTests` using recorded responses. CI never calls a live broker.
5. Register the adapter in DI under a name and select it in config. No changes to `Core` or `Application`.

---

## 5. Live mode

### 5.1 Daily timeline (IST)

| Time | What the bot does |
|---|---|
| 09:00 | The worker starts (Windows Task Scheduler). If today isn't a trading day, journal it and exit without messages. Check every broker session. If a login is needed, send the login link and keep checking every 2 minutes. |
| 09:30 + buffer | Fetch the 09:15 15-min candle for each enabled underlying. Compute H, L, M and send the range message. |
| Every 5-min close + buffer, 09:35 to 14:00 | Fetch the newly closed 5-min candle, plus the 15-min candle at :00, :15, :30 and :45. Feed them to the engine in time order. On a signal: select the strike, resolve the contract, fetch the option LTP, build the plan, send the alert, start the trade monitor. |
| While a trade is open | Get index prices every `[5]` s (stream if available, else poll quotes). Feed the exit engine. Send the exit alert. The day is over after the exit. |
| 14:00 | If no signal completed, send "no trade today" and stop fetching candles. |
| 15:15 | Time exit for any open trade. |
| 15:20 | Send the daily summary and close the journal. The worker exits by 15:35. |

### 5.2 Candle timing

- A candle is closed when now ≥ its close time. Request it at close + `[3]` s. If the provider hasn't returned it yet, retry every 2 s for up to `[30]` s.
- Still missing: skip this evaluation, journal it and alert ("NIFTY 10:05 candle late, check skipped").
- Use only candles whose close time is at or before now. Never use a forming candle.
- Validate each candle: low ≤ open, close ≤ high; start time on the expected boundary; no duplicates. Reject bad data, journal it and alert.

### 5.3 Resilience

- **Restart-safe:** on start or after a crash, rebuild today's state by replaying today's closed candles and the journal. Never re-alert or re-enter a signal the journal already has.
- **Late start:** if a signal completed before the bot was ready (for example a late login), journal and alert it as "missed", take no entry, and end the day.
- **API errors:** adapters retry with backoff. After `[3]` failures in a row, alert once and keep trying.
- **Stale prices:** during an open trade, if no price update succeeds for `[30]` s, alert at once: "price feed stale, watch the trade manually".
- **Kill switch:** `/stop` from the configured Telegram chat, or a `STOP` file in the working folder. No new entries afterwards. In Live mode, also exit open positions `[true]`.
- **Keep awake:** while running, keep the PC from sleeping (on Windows through `SetThreadExecutionState`, behind an `IKeepAwake` interface in Infrastructure).

### 5.4 Trading calendar

- `config/holidays.json` lists trading holidays and special sessions per exchange and year. The owner updates it yearly from the exchanges' official circulars.
- `check-config` warns if the current or next year is missing.

---

## 6. Backtester

- It uses the same engines as live mode. Only the data source differs: the Csv adapter or any market-data provider.
- **Signals** come from 5-min and 15-min candles, the same as live.
- **Exits** are simulated on 1-min candles where available, otherwise on 5-min candles (and the report says which). If the stop and a target both fall inside one candle's range, assume the stop hit first.
- **Entry** is at the completing candle's close.
- **Report** (console plus `reports/<run-id>/`): settings used; data range; days evaluated and days excluded (holidays, data gaps); signals; skipped signals by reason; trades; T1 wins; stops; time exits; win rate; average R; total R; maximum drawdown in R; longest losing streak; results by month and by weekday; and `trades.csv`. Optionally an estimated rupee result from lot size, delta and a per-trade cost from config, clearly labelled as an estimate.
- **Determinism:** two runs on the same data and settings produce identical output.
- **Parameter sweep (stretch goal):** run a grid over the skip limit {0.3, 0.4, 0.5}%, the confirmation path {either, 5-min pair only, 15-min only} and the exit mode, and report the results side by side. A sweep never changes live settings.
- **Downloader:** `orbbot download --provider fyers --underlying NIFTY --interval 1m|5m|15m --from <date> --to <date> --out data/`. It chunks requests within the provider's limits, can resume, and writes one CSV per instrument, interval and month.
- **CSV format:** `start_ist,open,high,low,close,volume`, with ISO 8601 times including the `+05:30` offset.

---

## 7. Notifications

### 7.1 Message templates

Plain text, with numbers in Indian digit grouping. These examples use the worked example from Section 10. Provider names in messages come from the configured adapters, never from code.

Startup:
```
ORB bot started · Mon 22 Dec · data: Fyers · orders: off
Watching NIFTY, SENSEX
```

Login needed:
```
Fyers login needed for today: <login link>
```

Range (09:30):
```
NIFTY range 09:15–09:30: H 25,880 · L 25,800 · M 25,840 (80 pts)
Skip limit: R above 0.4% of entry (about 104 pts)
```

Signal:
```
NIFTY · BUY CE · upside break
Confirmed 09:40 (2 × 5-min closes above H)
Entry 25,900 · R 60
SL 25,840 · T1 25,960 · T2 26,020 · T3 26,080
Option: NIFTY 25850 CE · exp <date> · LTP 182.50
Premium est. (Δ 0.65): SL ~143.50 · T1 ~221.50
Book at T1.
```

Exits:
```
NIFTY T1 hit at 25,960 (10:22) · +1.0R · option LTP 221.00 · book now
NIFTY stop hit at 25,840 (09:58) · −1.0R · done for today
NIFTY time exit 15:15 at 25,912 · +0.2R
```

No trade:
```
14:00 · no signal today
```

Daily summary (15:20):
```
Mon 22 Dec · 1 trade · NIFTY CE · +1.0R (T1)
Month so far: 9 trades · 5 W / 4 L · +1.0R
```

Warnings:
```
NIFTY 10:05 candle late, check skipped
Price feed stale for 30 s during an open trade · watch it manually
```

Skipped signals send no message; they appear only in the journal and reports.

### 7.2 Commands

Accept commands only from the configured Telegram chat ID and ignore all others.

- `/status`: today's ranges, arming state, open trade and levels.
- `/stop`: kill switch (Section 5.3).
- `/resume`: allow entries again, only before the entry cutoff.
- `/login <url>`: finish the broker login from the phone (Section 4.5).
- Confirm mode (Phase 4, optional): the signal alert carries **Place** and **Skip** buttons, valid for `[60]` s. No answer means skip.

### 7.3 Delivery

- All messages go through `INotifier`. Channels are configurable (Telegram, Console; email later).
- A failed send is retried `[3]` times and journaled. Notification failures never block the trading loop.

---

## 8. Order guardrails (Phases 4 and 5)

- **Modes:** `AlertsOnly` (default), `Paper`, `Live`.
- **Live needs all of:** `Execution:Mode=Live`, `ORBBOT_ENABLE_LIVE_ORDERS=true`, a ready broker session, and a configured static IP registered with the broker. Indian exchanges require retail API orders to come from a static IP whitelisted by the broker. Refuse Live mode if no static IP is configured; optionally check that the machine's public IP matches it.
- **Sizing:** lots = min(configured lots, floor(max loss per trade ÷ estimated loss per lot at the stop)). Estimated loss per lot = delta × R × lot size, plus a cost buffer. If that gives 0 lots, skip and alert.
- **Daily:** one trade, a maximum daily loss in rupees, no entries after the cutoff, flat by 15:15.
- **Entry orders:** marketable limit (LTP plus `[0.5]`%). Cancel and alert if not filled within `[20]` s.
- **Exit orders:** market, or marketable limit where the broker requires it.
- **Protective stop:** in Live mode, also place a broker-side stop on the option at the estimated stop premium minus a buffer `[true]`. It's a safety net if the bot dies. The bot still manages exits on index levels.
- **Idempotency:** each order carries a `ClientOrderId` built from date, underlying and signal. Never send it twice. On start, reconcile with `GetOpenPositionsAsync` before any action.
- **Rate:** never more than 10 orders a second; retail algos above that need exchange registration.
- Every order action is journaled and alerted.

---

## 9. Configuration

`appsettings.json`. Values shown as `<secret>` come from `dotnet user-secrets` or environment variables, never from committed files. Validate everything at startup and fail fast with clear messages (`orbbot check-config`). Broker and Telegram sections bind to options classes inside their own adapters; `Core` never reads them.

```json
{
  "Orb": {
    "Underlyings": [
      { "Code": "NIFTY",  "Exchange": "NSE", "Enabled": true },
      { "Code": "SENSEX", "Exchange": "BSE", "Enabled": true }
    ],
    "TieBreak": "NIFTY",
    "RangeStart": "09:15",
    "RangeEnd": "09:30",
    "ConfirmFiveMinCloses": 2,
    "AllowFifteenMinClose": true,
    "EntryCutoff": "14:00",
    "TimeExit": "15:15",
    "SkipRiskPercent": 0.4,
    "AfterSkip": "RearmAfterCloseInside",
    "TargetMultiples": [ 1, 2, 3 ],
    "ExitMode": "BookAtT1",
    "MaxTradesPerDay": 1,
    "ItmDepth": 1,
    "Expiry": "NearestWeekly",
    "DefaultDelta": 0.65
  },
  "Mcx": {
    "Enabled": false,
    "Underlying": "CRUDEOIL",
    "RangeStart": "17:00",
    "RangeEnd": "17:15",
    "EntryCutoff": "22:00",
    "TimeExit": "23:00",
    "MaxTradesPerEvening": 1,
    "NewsBlackout": { "DayOfWeek": "Wednesday", "TimeIst": "21:00", "MinutesBefore": 15, "MinutesAfter": 15 }
  },
  "Providers": {
    "MarketData": "Fyers",
    "Catalog": "Fyers",
    "Session": "Fyers",
    "Execution": "None"
  },
  "Execution": {
    "Mode": "AlertsOnly",
    "Lots": 1,
    "MaxLossPerTradeRupees": 0,
    "MaxDailyLossRupees": 0,
    "EntryLimitBufferPercent": 0.5,
    "EntryFillTimeoutSeconds": 20,
    "ProtectiveStop": true,
    "ExitOnKillSwitch": true,
    "StaticIp": ""
  },
  "Timing": {
    "CandleCloseBufferSeconds": 3,
    "CandleRetrySeconds": 30,
    "PricePollSeconds": 5,
    "StaleFeedSeconds": 30,
    "ApiFailureAlertThreshold": 3
  },
  "Notifications": { "Channels": [ "Telegram", "Console" ] },
  "Journal": { "Path": "data/journal.db" },
  "Calendar": { "Path": "config/holidays.json" },
  "Fyers": {
    "AppId": "<secret>",
    "SecretKey": "<secret>",
    "RedirectUri": "http://127.0.0.1:5005/callback",
    "MaxDataCallsPerMinute": 40
  },
  "Telegram": { "BotToken": "<secret>", "ChatId": "<secret>" }
}
```

---

## 10. Tests

Phase 1 must cover items 1–25; later phases add the rest. Worked example: L 25,800, H 25,880, so M 25,840. Use `FakeTimeProvider` for anything time-based.

**Signal engine**

1. 5-min closes above H at 09:35 (25,890) and 09:40 (25,900) → upside signal at 09:40; entry 25,900; R 60; SL 25,840; T1 25,960; T2 26,020; T3 26,080.
2. The downside mirror → PE signal with levels below entry.
3. A wick above H with a close inside → no signal; the count stays 0.
4. One close above H, then a close inside → count resets; a later pair above H → signal at the second close of the later pair.
5. 5-min closes inside, inside, above, with the 09:30–09:45 15-min candle closing above H → signal at 09:45 through the 15-min path.
6. Both paths complete at the same close → one signal with both reasons.
7. A close exactly at H → inside, not above.
8. A signal completing at 14:00 → valid. At 14:05 → ignored.
9. R above 0.4% of entry → skipped, journaled, no alert; that direction re-arms only after a 5-min close inside the range.
10. Wide range: L 25,700, H 25,920, so M 25,810. An upside signal at 25,930 has R 120, above 0.4% of entry (103.72) → skipped. A downside signal at 25,690 has R 120, above 102.76 → skipped.
11. A close above H followed by a close below L → upside count resets, downside count becomes 1.

**Exit engine**

12. CE: the index touches M before T1 → stop, −1R.
13. CE: the index reaches T1 → exit at T1, +1R (BookAtT1).
14. In a backtest, one candle spans both the stop and T1 → stop assumed first.
15. Time exit at 15:15 with the index at 25,912 → +0.2R.
16. Runners mode: half at T1, stop to entry; T2 moves the stop to T1; the rest exits at T3.
17. PE mirrors of 12 and 13.

**Day limits**

18. NIFTY signals at 09:40, SENSEX at 09:50 → only NIFTY trades.
19. Both signal on the same close → NIFTY (tie-break).
20. After a stop-out, later signals are ignored.
21. No signal by 14:00 → "no trade today" sent exactly once.
22. Weekend or holiday → no run and no messages.

**Strike selection and estimates**

23. CE with the index at 25,900 and strikes every 50 → 25,850 CE. Index at 25,860 → 25,850 CE. PE with the index at 25,900 → 25,950 PE.
24. Strikes and lot size come from the catalog: a fake catalog with uneven strikes still selects correctly.
25. LTP 182.50, delta 0.65, entry 25,900 → estimated premium 143.50 at SL 25,840 and 221.50 at T1 25,960.

**Live pipeline (Phase 3)**

26. Replaying a recorded day through the live orchestrator with `FakeTimeProvider` gives the same signals and exits as the backtester for that day.
27. A late candle → that evaluation is skipped and alerted; no crash.
28. A restart mid-day → state rebuilt from journal and candles; no duplicate alerts or orders.
29. A late start after a signal already completed → "missed" alert, no entry, day over.

**Adapters (contract tests, recorded responses)**

30. Canonical ↔ broker symbol mapping round-trips.
31. Candle parsing keeps IST times and order.
32. The rate limiter never exceeds the configured calls per minute.
33. Session status maps correctly (Ready, NeedsLogin, Error).

**Guardrails (Phase 5)**

34. Live mode is refused without `ORBBOT_ENABLE_LIVE_ORDERS=true` or without a static IP.
35. Lot sizing respects `MaxLossPerTradeRupees`.
36. A duplicate `ClientOrderId` never sends a second order.

---

## 11. Phases and acceptance

**Phase 0: repo and skeleton** (`SP/feature/phase-0-setup`)
- Solution and projects; `Directory.Build.props` (net10.0, nullable on, implicit usings, warnings as errors, analyzers); `.editorconfig`; `.gitignore` (data, reports, logs, secrets); README; `CLAUDE.md`; `docs/SPEC.md`; GitHub Actions CI (restore, build, test).
- Done when `dotnet build` and `dotnet test` pass locally and in CI.

**Phase 1: core engine** (`SP/feature/phase-1-core-engine`)
- Domain types, settings and validation, signal engine, risk filter, exit engine, strike selector, premium estimate, day budget, trading calendar.
- Done when tests 1–25 pass and the engines have no I/O or clock access.

**Phase 2: backtester** (`SP/feature/phase-2-backtester`)
- Csv adapter; Fyers market-data adapter (history only) and downloader; backtest runner; report; sweep as a stretch goal.
- Done when tests 30–33 pass for the Fyers adapter, a year of NIFTY and SENSEX candles downloads within the rate limits, `orbbot backtest` produces the report, two runs give identical output, and a hand-built CSV of the worked example reproduces test 1.

**Phase 3: live alerts** (`SP/feature/phase-3-live-alerts`)
- Fyers session and login, live orchestrator, candle timing, trade monitor, Telegram notifier and commands, journal, daily summary, resilience features, keep-awake, and Task Scheduler setup steps in the README.
- Done when tests 26–29 pass and a full market day runs end to end: the range message, then either a signal with its exit or "no trade today".
- Then run alerts only for 2–4 weeks before Phase 4.

**Phase 4: paper trading** (`SP/feature/phase-4-paper`)
- Paper executor, rupee P&L from lot size, optional confirm buttons, weekly summary.
- Done when paper trades match the alerts one to one in the journal for a full week.

**Phase 5: live orders** (`SP/feature/phase-5-live-orders`), only when the owner asks
- Dhan executor (or another broker's), the Section 8 guardrails, reconciliation and protective stop.
- Done when tests 34–36 pass and one supervised 1-lot live trade completes with correct journal entries.

**Phase 6: MCX crude variant** (`SP/feature/phase-6-mcx`), optional
- Section 3.9 rules. Backtest first, alerts second.

---

## 12. Engineering conventions

- **Branch first:** create a branch from `main` before any change, named `SP/feature/<name>` or `SP/bugfix/<name>`.
- **Commits:** small and descriptive. No `Co-Authored-By` trailers and no "Generated with" lines in commits or PRs.
- **PRs:** one per phase; merge only when CI is green.
- **SOLID:** one reason to change per class; extend through new adapters and strategies instead of editing the core; depend on interfaces; keep interfaces small.
- **Errors:** no silent failures. Catch specific exceptions, log them with context (underlying, candle time, order ID), then return a structured result or throw a clear, actionable error. Expected outcomes (no signal, skipped, late data) are results, not exceptions. No empty catch blocks.
- **Documentation:** XML doc comments on every public type and member, covering parameters, return values and exceptions. Comments explain why (business rules, edge cases), not what.
- **Style:** readability over cleverness; small, pure functions; immutable records for domain data; `decimal` for prices.
- **Logging:** Serilog, structured, console plus rolling file, secrets redacted.
- **Dependencies:** prefer the base class library and `Microsoft.Extensions.*`. Expected packages: Serilog, Microsoft.Data.Sqlite, Telegram.Bot, xUnit, Microsoft.Extensions.TimeProvider.Testing. Broker SDKs only inside their adapter projects.

---

## 13. Open decisions (defaults until the owner changes them)

| Decision | Default |
|---|---|
| Lots per trade, or max loss per trade | 1 lot; alerts only, so no sizing yet |
| Index when both signal on the same close | NIFTY |
| Contract on expiry day | Nearest weekly, even if it expires that day |
| Holding past T1 | No: book the whole position at T1 |
| Skip limit | 0.4% of entry (tune with the backtest) |
| After a skipped signal | Re-arm only after a 5-min close back inside the range |
| Signal missed because the bot started late | Alert, no entry, day over |
| Crude range candle | 17:00–17:15 (trial) |

---

## 14. Compliance and risk

- This is a personal tool for the owner's own account. It is not investment advice.
- Under the SEBI retail algo framework in force since 1 April 2026, orders placed through a broker API must come from a static IP whitelisted by the broker, with a daily 2FA login, and unregistered algos must stay under 10 orders a second. Re-check the current broker and exchange rules before Phase 5.
- Alerts-only mode reads data and sends messages; it doesn't place orders, so it needs no static IP.

---

## Appendix A: CLAUDE.md to create

~~~markdown
# ORB Bot

Personal opening range breakout (ORB) bot for NIFTY 50 and SENSEX options.
Full spec: docs/SPEC.md. Read it before changing behaviour.

## Non-negotiables
- The strategy rules in docs/SPEC.md section 3 are the owner's trading system. Implement them exactly. Never change a rule, default or edge case without asking.
- No real orders unless Execution:Mode=Live AND ORBBOT_ENABLE_LIVE_ORDERS=true.
- Broker-agnostic: no broker SDK, symbol format or broker enum outside src/OrbBot.Adapters.*.
- Engines are pure and deterministic. Read time only through TimeProvider; all times are IST.
- Never guess missing data: skip, journal, alert.
- Never log, commit or send secrets.

## Git
- Branch from main before any change: SP/feature/<name> or SP/bugfix/<name>.
- No Co-Authored-By trailers or "Generated with" lines in commits or PRs.
- One PR per phase. Merge only when CI is green.

## Code
- .NET 10, C#, nullable on, warnings as errors.
- SOLID, dependency injection, small focused classes, immutable records, decimal for prices.
- Catch specific exceptions, log with context, return structured results for expected outcomes. No empty catch blocks.
- XML doc comments on public APIs. Comments explain why, not what.

## Commands
- Build: dotnet build
- Test: dotnet test
- Download history: dotnet run --project src/OrbBot.Cli -- download --provider fyers --underlying NIFTY --interval 5m --from <date> --to <date>
- Backtest: dotnet run --project src/OrbBot.Cli -- backtest --underlying NIFTY --from <date> --to <date>
- Live alerts: dotnet run --project src/OrbBot.Worker

## Testing
- Every rule in docs/SPEC.md section 3 has a test (section 10 lists them). Add a failing test before fixing a bug.
- Adapters pass the shared contract tests with recorded responses. CI never calls a live broker.
~~~
