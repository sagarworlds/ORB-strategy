# 0002: Phase 2 (backtester) choices

Status: proposed, for the owner to confirm or change. Section numbers refer to `docs/SPEC.md`.

## Ports and adapters

1. **`ICandleSource`, not `IMarketDataProvider`.** The spec's port bundles history and quotes. The CSV adapter has no
   quotes, and section 4.1 says no adapter is forced to implement what it cannot support, so history is its own port.
   Quotes get their own small port in Phase 3 and a broker can implement both.
2. **`ICandleArchive`** is a second small port so the downloader can store months without knowing about CSV. The CSV
   adapter implements both.
3. **Plain REST for Fyers, not the `fyers-api-v3` SDK.** The adapter needs two endpoints, REST is easy to test with
   recorded responses, and it avoids a dependency whose behaviour cannot be checked offline.
4. **The rate limiter is `CallThrottle` in `Core`, not `System.Threading.RateLimiting`.** The built-in limiter uses real
   timers, so "never more than N a minute" cannot be tested without waiting minutes; this one runs on `TimeProvider`.
   It sits in `Core` because adapters may only depend on `Core`. Limits are the spec's with headroom
   (4/second, 40/minute, 4,500/day) and configurable. The daily count lives in the process, so it resets between runs.

## Downloader (section 6)

5. **The unit is a calendar month**, always fetched whole, so a stored file is a complete month and a rerun resumes
   by skipping stored finished months. The month in progress is fetched again on every run.
6. **A candle that has not closed yet is never stored** (section 5.2: never use a forming candle).
7. **CSV layout:** `data/{CODE}_{1m|5m|15m}_{yyyy-MM}.csv`, header `start_ist,open,high,low,close,volume`. A file is written
   to a temporary name and renamed, so a file that exists is complete. Only spot indices are stored for now.

## Backtester (section 6)

8. **Day accounting:** a day is *excluded* as weekend, holiday (a weekday no watched exchange trades) or data gap (a
   trading day with no opening range candle for any watched underlying). If only one underlying lacks its range candle
   the day still runs and a note says so.
9. **Exit candles:** 1-minute, and if those do not reach the time exit for that trade, 5-minute. Each trade records which.
   A trade neither can resolve is listed as *unresolved* and left out of the statistics; its outcome is never guessed.
10. **Statistics:** a win is a trade above 0R; a loss is 0R or below. Maximum drawdown is the largest fall from a running
    peak of cumulative R, trades in date order, starting from 0. Win rate, average R and total R use resolved trades only.
11. **Reproducibility:** the report has no clock, no machine culture and a fixed order. The run id is the date range,
    underlyings and a short hash of the settings, so the same run overwrites its own folder. The data is not part of the
    id, so re-running after the data changed replaces that folder.
12. **Rupee estimate** is optional (`--lot-size`, `--cost-per-trade`) and labelled a rough estimate: result in points x delta
    x lot size x lots, minus costs. It ignores gamma, time decay, spreads and slippage.
13. **The calendar file is required** for a backtest, so a holiday is never mistaken for a data gap. `--underlying` filters
    the watched underlyings; if the tie-break one is filtered out, the first remaining one takes its place for that run.

## Not done

14. **Parameter sweep (stretch goal) is not built.** The "15-minute only" cell needs a way to switch the 5-minute pair off,
    which is a new strategy setting, so it needs the owner's say-so first.
15. **"A year downloads within the limits"** is proven against a fake Fyers server on a fake clock (72 calls, never more than
    40 in any minute). It has not been run against the live service; see `docs/adapters/fyers.md`.
