# 0004: Phase 4 (paper trading) choices

Status: proposed, for the owner to confirm or change. Section numbers refer to `docs/SPEC.md`. Nothing here changes a rule in
section 3: the same engines decide every entry and exit; paper trading only turns each alert into a simulated order.

## What was left out, and why

1. **Confirm buttons (Place / Skip) are not built.** The spec calls them optional. Telegram callback routing cannot be verified
   without the live service, and a paper run is only a fair test of the strategy if every alert becomes an order the same way.
   Orders are placed automatically in `Paper` mode.
2. **Test 34 (Live refused without `ORBBOT_ENABLE_LIVE_ORDERS` and a static IP) belongs to Phase 5.** For now `Live` is refused when
   the configuration is read, naming the variable it will also need.

## Sizing (8)

3. **Loss per lot = |delta| x R x lot size + `CostPerTradeRupees`.** R is the index distance to the stop; delta converts it to
   option points. Lots = min(configured lots, floor(cap / loss per lot)), where cap is the smaller of the non-zero per-trade and
   per-day limits. With one trade a day the daily limit limits that trade too.
4. **A limit of 0 means no limit**, and `check-config` warns when neither is set in paper mode.
5. **If the limit does not afford one lot there is no order.** The signal alert still goes out, then a "no order for this signal:
   <reason>" line. A reason is also journaled (`order-skipped:<id>`), so a restart does not repeat it.
6. **Runners mode needs at least 2 lots** to split the exit; a limit that affords one lot is skipped for that reason, not traded as one.
7. **Lot size: the catalog wins, `Execution:LotSizes` is the fallback.** The fallback is the owner's number, and exchanges change lot
   sizes, so `check-config` warns when it is in use. With neither, no order is placed and the message says which key to set.

## Orders (4.5, 8)

8. **Entry is a marketable limit**: the option's last price x (1 + 0.5%), rounded up to the tick, so a fast move cannot fill it far
   away. It is cancelled if not filled in 20 s, and then nothing is open and the owner is told.
9. **Exits are market orders**, tried up to three times, each attempt under its own stable id (`...-SELL0`, `...-SELL0-R1`).
10. **Order ids are `ORB-<yyyyMMdd>-<CODE>-<HHmm>-BUY` / `-SELL<n>`.** The same signal always gets the same id, so a duplicate request
    returns the first answer and never sends a second order (test 36).
11. **The journal is the source of truth.** An order is placed only if the journal has no record of its id; after a restart the
    simulated account is rebuilt from the journal. If the two disagree about open positions, orders halt and the owner is alerted.
12. **No entry more than 60 s after the signal.** After a restart long past the signal, an order would be a different trade from the
    one alerted; it is skipped and said so.
13. **At most 10 orders a second**, shared by entry and exits.

## Paper fills and results

14. **Fills are pessimistic by default**: 0.5% worse than the last price (a buy above it, a sell below it), rounded to the tick against
    the trader. Set `Paper:SlippagePercent` to change it. A paper run that only works with zero slippage has not shown an edge.
15. **Result = (exit - entry) x units - `CostPerTradeRupees`**, from the simulated fills, not from the index move. Amounts are
    written "Rs" (a true minus sign for losses) so every console shows them.

## Kill switch (5.3)

16. **In `Paper` mode `/stop` closes the open position** at market; in `AlertsOnly` it still only stops new entries, as in Phase 3.
    `Execution:ExitOnKillSwitch=false` keeps the paper position open instead.

## Messages and summaries (7)

17. **Paper messages are added to the alert flow, never in place of it**: the signal alert first, then the fill; after the exit alert,
    the sale and the result.
18. **The 15:20 summary gains a "Paper:" line** (today and the month) in paper mode only.
19. **Weekly summary** on the last trading day of the ISO week (Monday to Sunday) by the calendar for the watched exchanges, so a
    holiday Friday moves it to Thursday. It follows that day's summary, once per week, and covers all closed trades that week (in R),
    plus rupees in paper mode.

## How it is tested

20. The acceptance test runs Mon 14 to Fri 18 Dec 2026 through the live session: three signals, three buys, three sells with the
    matching ids, the results worked out by hand, and one weekly summary on Friday. Other tests cover sizing, the lot-size fallback,
    an unfilled entry, restarts, the kill switch, Runners, and the reconciliation halt.
21. **Unverified:** nothing here talks to a broker, so Phase 4 does not test Fyers order behaviour (and the Fyers calls from Phase 3 are
    still unconfirmed; see `docs/adapters/fyers.md`).
