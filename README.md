# ORB Bot

A personal bot that watches NIFTY 50 and SENSEX, applies the owner's opening range breakout (ORB) rules
exactly, alerts on setups and exits, journals everything and backtests the same rules. Order placement
comes later and only on request. It does not depend on any one broker.

- Full specification: [docs/SPEC.md](docs/SPEC.md). Section 3 is the trading system and must not be changed without the owner's say-so.
- Working rules for Claude Code: [CLAUDE.md](CLAUDE.md).

> Personal tool for the owner's own account. Not investment advice. By default it places **no orders**:
> real orders need `Execution:Mode=Live` **and** the environment variable `ORBBOT_ENABLE_LIVE_ORDERS=true`.

## Status

| Phase | Scope | State |
|---|---|---|
| 0 | Repo and skeleton | done |
| 1 | Core engine | done |
| 2 | Backtester | done |
| 3 | Live alerts | done |
| 4 | Paper trading | in progress |
| 5 | Live orders (only when the owner asks) | in progress: **no live orders possible yet** |
| 6 | MCX crude variant (optional) | not started |

## Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download)

## Build and test

```bash
dotnet build
dotnet test
```

The build treats warnings as errors. Public members need XML doc comments, and `DateTime.Now`
and its relatives are banned (read time through `TimeProvider`; see `BannedSymbols.txt`).

## Layout

```
src/
  OrbBot.Core/                    Domain, strategy engines and ports. Base class library only.
  OrbBot.Application/             Use cases: live session, trade monitor, backtest runner.
  OrbBot.Infrastructure/          Journal, calendar, config validation, console notifier, kill switch.
  OrbBot.Adapters.Fyers/          Market data, instrument catalog, broker session.
  OrbBot.Adapters.Dhan/           Order execution (Phase 5).
  OrbBot.Adapters.Paper/          Simulated order execution (Phase 4).
  OrbBot.Adapters.Csv/            Replays candles from CSV files.
  OrbBot.Notifications.Telegram/  Telegram notifier and command listener.
  OrbBot.Composition/             Wires the adapters together and checks the configuration; shared by Worker and Cli.
  OrbBot.Worker/                  Generic Host for live mode.
  OrbBot.Cli/                     backtest, download, login, check-config (replay comes later).
tests/                            One test project per layer, plus shared adapter contract tests.
config/                           Example settings and holiday calendars.
data/, reports/                   Git-ignored runtime output.
docs/                             The spec and decision records.
```

Dependencies point inward: `Core` ← `Application` ← adapters and hosts. `ProjectGraphTests` in
`tests/OrbBot.Adapters.ContractTests` fails the build if a project references something its layer must not.

## Download history and backtest

```bash
# Once: store the Fyers credentials outside the repository
dotnet user-secrets set "Fyers:AppId" "<your app id>" --project src/OrbBot.Cli
dotnet user-secrets set "Fyers:AccessToken" "<today's access token>" --project src/OrbBot.Cli
```

```bash
# Download a year of 5-minute NIFTY candles into data/ (rerun the same command to resume)
dotnet run --project src/OrbBot.Cli -- download --underlying NIFTY --interval 5m --from 2026-01-01 --to 2026-12-31
```

```bash
# Backtest; the report is printed and written to reports/<run-id>/
dotnet run --project src/OrbBot.Cli -- backtest --from 2026-01-01 --to 2026-12-31
```

Download 15-minute, 5-minute and 1-minute candles for each index first: signals use the first two, exits use 1-minute.
The access token is today's: run `orbbot login` first (it stores the token encrypted, and `download` and `backtest` use it). Run a command with no
options to see its usage. Read [docs/adapters/fyers.md](docs/adapters/fyers.md) first: some Fyers API details are still
unverified.

## Run the bot (alerts only)

The bot watches NIFTY and SENSEX, sends you the range, the setup when it completes, the exit and a daily summary, and writes
every decision to a journal. **In this mode it places no orders.** `Execution:Mode` is `AlertsOnly` by default; `Paper` adds simulated
orders (see below). `Live` is refused until a broker order adapter exists.

### One-time setup

1. **Secrets.** They stay out of the repository, in user secrets (or `Fyers__AppId`-style environment variables):

   ```bash
   dotnet user-secrets set "Fyers:AppId" "<app id>" --project src/OrbBot.Cli
   dotnet user-secrets set "Fyers:SecretKey" "<app secret>" --project src/OrbBot.Cli
   dotnet user-secrets set "Telegram:BotToken" "<token from BotFather>" --project src/OrbBot.Cli
   dotnet user-secrets set "Telegram:ChatId" "<your chat id>" --project src/OrbBot.Cli
   ```

   In the Fyers app settings the redirect URL must be exactly `Fyers:RedirectUri` (default `http://127.0.0.1:5005/callback`).
2. **Settings.** Copy [config/appsettings.example.json](config/appsettings.example.json) to `config/appsettings.json` and edit.
3. **Holiday calendar.** Create `config/holidays.json` from the exchanges' circulars (format: [config/holidays.example.json](config/holidays.example.json)).
4. **Check everything:**

   ```bash
   dotnet run --project src/OrbBot.Cli -- check-config
   ```

   It lists every problem at once, warns about a calendar missing this or next year, and never calls a broker.

### The daily login

Fyers needs a login every morning, and it is always a step you do yourself; the bot never sees your password. Either:

- **On the PC:** `dotnet run --project src/OrbBot.Cli -- login` opens the Fyers page, catches the redirect on 127.0.0.1 and stores
  today's token, encrypted. The worker also opens the page itself if it starts without a login.
- **From the phone:** the bot sends you the login link on Telegram. Log in, copy the address the browser ends up on, and send
  `/login <that address>`. The bot deletes your message once it has read the code.

### Starting it every morning (Windows Task Scheduler)

Publish once, and again after each update:

```bash
dotnet publish src/OrbBot.Worker -c Release -o publish
```

Then in Task Scheduler choose **Create Task** (not Basic Task):

1. **General:** name `ORB bot`; *Run only when user is logged on* (the login page and the key protection need your session).
2. **Triggers:** New, *Weekly*, Monday to Friday, start **09:00**. The bot exits quietly on exchange holidays.
3. **Actions:** *Start a program*. Program: `<repo>\publish\orbbot-worker.exe`. **Start in:** `<repo>` (so `config`, `data`, `logs` and `STOP` resolve).
4. **Conditions:** tick *Wake the computer to run this task*; untick *Start only if the computer is on AC power* on a laptop.
5. **Settings:** tick *Run task as soon as possible after a scheduled start is missed*; tick *If the task fails, restart every 1 minute*
   up to 3 times (a restart rebuilds the day from the journal and never alerts twice); *Stop the task if it runs longer than* 8 hours.

The worker keeps the PC from sleeping while it runs and exits after the 15:20 summary (before 15:35).

### What a day looks like

| Time (IST) | What you get |
|---|---|
| 09:00 | "ORB bot started" and, if needed, the login link |
| 09:30 | The range for each index, with the skip limit |
| 09:40 onward | The setup the moment it completes (entry, SL, T1-T3, option and estimated premiums), or nothing |
| While a trade is open | The exit as soon as the index touches the stop or T1, or at 15:15 |
| 14:00 | "no signal today" if nothing completed |
| 15:20 | The daily summary |

Signals the risk filter skips are journaled, not alerted. Warnings go to the same chat: a candle that is late, a price feed that
has gone stale during a trade, a login that is needed.

### Commands (Telegram, from your chat only)

| Command | What it does |
|---|---|
| `/status` | Today's ranges, arming, and the open trade with its levels |
| `/stop` | Kill switch: no new entries. An open trade is still watched. A file named `STOP` in the working folder does the same |
| `/resume` | Entries allowed again, before 14:00. The bot catches up on what closed meanwhile; a signal that formed while entries were off counts as missed |
| `/login <url>` | Finish the broker login from your phone |

### Paper trading

Set `Execution:Mode` to `Paper` and `Providers:Execution` to `Paper` (`check-config` refuses a mismatch). The bot then also
**simulates** the orders it would place, against the live option price, and reports them in rupees. No order is ever sent to a broker.

- **Sizing.** `Execution:MaxLossPerTradeRupees` and `MaxDailyLossRupees` (0 means no limit) cap the lots: the estimated loss per
  lot at the stop is delta x R x lot size plus `CostPerTradeRupees`, and lots = min(`Execution:Lots`, floor(cap / loss per lot)).
  If even one lot is too much, there is no order: you still get the alert, plus a line saying why.
- **Lot size** comes from the instrument catalog. The Fyers option chain does not carry it, so add
  `Execution:LotSizes` (for example `{ "NIFTY": 75 }`, from the exchange circular) and `Execution:OptionTickSize`. `check-config`
  warns that these go stale when an exchange changes a lot size.
- **Entry** is a marketable limit: last price + `EntryLimitBufferPercent` (0.5), rounded up to the tick, cancelled if not filled in
  `EntryFillTimeoutSeconds` (20). **Exits** are market orders. Fills are `Paper:SlippagePercent` (0.5) worse than the last price,
  rounded against you, so paper results are not flattering.
- **Result** per trade = (exit - entry) x units, minus `CostPerTradeRupees`. Each exit message ends with it; the 15:20 summary adds
  a "Paper:" line with the day and the month, and on the last trading day of the ISO week a weekly summary follows.
- **Safe to restart.** Every order has a stable id such as `ORB-20261222-NIFTY-0940-BUY`, kept in the journal; a restart rebuilds
  the paper position from it and never orders twice. If the journal and the simulated account disagree, orders halt and you are told.
- **`/stop` closes the paper position** (alerts-only mode just stops new entries, as before; `Execution:ExitOnKillSwitch` can turn
  this off).
- Confirm buttons (Place / Skip in Telegram) are not built; paper orders go out automatically. See
  [docs/decisions/0004-phase-4-choices.md](docs/decisions/0004-phase-4-choices.md).

### Live orders (not usable yet)

The order handling and its guardrails are built and tested against a fake broker, but **no broker adapter places real orders**, so
`Execution:Mode=Live` is always refused. Dhan is the next piece. When it exists, Live will need all of:

- `Execution:Mode=Live`, and the environment variable `ORBBOT_ENABLE_LIVE_ORDERS=true` (a settings file cannot turn it on).
- `Execution:StaticIp`: the public static IP registered with your broker.
- A broker login for the day.
- `Execution:ProtectiveStopBufferPercent` and `ProtectiveStopLimitPercent`, unless `ProtectiveStop` is `false`. They are your
  numbers, with no default: the stop rests that far below the option's estimated price at the index stop, with its limit that far
  below the trigger. It is only a safety net; a fall faster than the limit leaves it unfilled.

The bot sells only what it bought and the broker still shows. When it cannot be sure (no answer to an order, a stop that will not
cancel, positions that cannot be read) it sells nothing and tells you to check. **If you close the bot's position by hand, expect a
warning**, and do not sell options of the same contract alongside it. See
[docs/decisions/0005-phase-5-choices.md](docs/decisions/0005-phase-5-choices.md).

### If something goes wrong

- **The PC restarted mid-day:** start the worker again. It rebuilds from the journal and the day's candles; nothing is alerted twice.
  If a signal completed while it was down, you get one "missed" message, no entry is made, and the day is over.
- **Logs:** `logs/orbbot-worker-*.log` (structured, no secrets). **Journal:** `data/journal.db` (SQLite).
- **Read [docs/adapters/fyers.md](docs/adapters/fyers.md) first:** the Fyers calls were written without access to Fyers' documentation, and the
  page lists exactly what to confirm on your first run. A wrong assumption makes the alert say what it could not do rather than guess.

## Holiday calendar

The bot does not run on weekends, exchange holidays or special sessions such as Muhurat trading. Holidays come from
`config/holidays.json`, which you create and update each year from the exchanges' official circulars. Copy
[config/holidays.example.json](config/holidays.example.json) for the format; it is a sample, not a real calendar.
Interpretations the engines make where the spec is silent are in [docs/decisions](docs/decisions).

## Configuration and secrets

Copy the settings you need from [config/appsettings.example.json](config/appsettings.example.json).
Secrets (Fyers keys, Telegram bot token and chat ID) go in `dotnet user-secrets` or environment
variables. Never commit them. The daily broker login stays a manual 2FA step.
