# 0001: How Phase 1 reads the spec where it is silent

Status: proposed, for the owner to confirm or change. Section numbers refer to `docs/SPEC.md`.

None of these change a rule in section 3 for complete data. They fix behaviour the spec leaves open so the
engines never have to guess. Items marked **Owner decision** would change trading behaviour if answered differently.

## Signal engine (3.3, 3.4)

1. **Batch input.** `OrbSignalEngine` takes the candles of one underlying that close at the same moment, so the
   "5-minute first, then 15-minute, one signal with both reasons" rule is unambiguous. `DayEngine` groups any list of
   candles by close time and feeds them in order, so live, replay and backtest all take the same path.
2. **Entry level when both paths complete at one close** is the 5-minute candle's close (it is evaluated first).
   In real data the 5- and 15-minute closes at the same instant are equal.
3. **A missing 5-minute candle breaks "consecutive".** If a 5-minute candle is absent between two processed ones, the
   counts restart. Without this, closes at 09:35 and 09:45 could pair up across a hole (section 2: never fill gaps).
   No effect on complete data.
4. **After a skip** the direction is disarmed for both the 5-minute and the 15-minute path, and nothing counts until a
   5-minute close lands inside the range (a close exactly at H or L is inside). A close beyond the opposite side does
   not re-arm.
5. **Bad candles are refused, not repaired:** inconsistent OHLC, off-boundary start, duplicate or older start,
   option-chart candle, wrong day, unknown underlying, or no range yet. Each becomes a `CandleRejected` event for the
   journal and alert; routine out-of-window candles (before 09:30, after the cutoff, 1-minute) are silently not considered.

## Day rules (3.7)

6. **Owner decision: `MaxTradesPerDay` must be 1.** The spec says "any exit ends the day", which does not combine with
   more than one trade a day (what if the second index signals while the first trade is open?). The validator refuses
   other values until the owner defines it.
7. **"No trade today"** is produced by `DayEngine.CloseEntryWindow`, which the orchestrator calls once the candles
   closing at the cutoff have been fed in (a signal closing exactly at 14:00 is valid, so the check cannot fire before
   them). It yields the event once; skipped signals still count as "no trade".
8. **Non-trading days are silent.** If no enabled underlying's exchange trades that date, the day is `NotTradingDay` and
   every engine call returns no events, so no message can be sent. If only one exchange is closed, the other is watched.

## Exits (3.6, 6)

9. **Order within one update:** stop, then targets, then time exit.
10. **Live ticks** exit at the observed price, so a gap through the stop records the real, worse level and R.
11. **Candle simulation (backtests)** assumes the worst path: adverse extreme, favourable extreme, adverse again. So a
    candle holding both stop and T1 is a stop (test 14), and in Runners mode a stop moved to entry is tested against the
    same candle's low. Exits are recorded at the stop or target level, or at the open if the candle opened beyond the
    stop, and are timed at the candle's close. A time exit uses the candle's close.

## Estimates and calendar (3.8, 5.4)

12. **Premium estimates are floored at zero**; a straight-line delta estimate can otherwise go negative far from entry.
13. **`config/holidays.json` is not shipped.** Holidays must come from the exchanges' circulars, so only
    `config/holidays.example.json` (a format sample, not a real calendar) is committed. For a year the file does not
    cover, only weekends are skipped and `CoverageWarnings` says what to add (for `check-config`).
14. **Special sessions** such as Muhurat trading are listed per exchange and year and are treated as days the bot does not run.
