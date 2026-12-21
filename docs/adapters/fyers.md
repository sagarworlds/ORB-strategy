# Fyers adapter notes

What `OrbBot.Adapters.Fyers` does (Phases 2 and 3): historical candles, live index and option quotes, the daily login, and
expiries and strikes from the option chain, for NIFTY, BANKNIFTY and SENSEX, over plain REST. Everything Fyers-specific
stays inside this project.

## Read this before trusting a download

The Fyers documentation (fyers.in) could not be opened from the environment this adapter was written in, so several
details below are **assumptions taken from memory of the v3 API and from forum posts, not read from the official docs**.
The test responses in `tests/OrbBot.Adapters.Fyers.Tests/Fixtures.cs` are hand-built to match those assumptions; they are
not recordings of the live service.

| Item | Status | What the adapter assumes | If it is wrong |
|---|---|---|---|
| Host and path | Seen in a Fyers staff forum example | `GET https://api-t1.fyers.in/data/history` | Set `Fyers:BaseUrl` |
| Query parameters | Seen in the same example | `symbol`, `resolution`, `date_format=1`, `range_from`, `range_to` | Edit `FyersHistoryClient.FetchChunkAsync` |
| Index symbols | `NSE:NIFTY50-INDEX` seen working on v3; `BSE:SENSEX-INDEX` **not confirmed** | table in `FyersSymbolMapper` | A -300 error ("invalid symbol") names it; fix the table |
| Resolutions | Assumed | minutes as `1`, `5`, `15` | `FyersSymbolMapper.Resolution` |
| `Authorization` header | **Not confirmed** | `appId:accessToken` | 401/403 or -15/-16 errors; edit `SendAsync` |
| Response layout | **Not confirmed** | `{"s":"ok","candles":[[epoch,o,h,l,c,v],...]}`, `no_data` when empty | The parser reports `DataCorrupt`; edit `FyersHistoryParser` |
| Timestamp meaning | **Not confirmed** | UTC epoch seconds | Guarded, see below |
| Error codes | **Not confirmed** | -15 and -16 mean login needed, -300 invalid symbol, 429 rate limit | Unknown codes surface as `ProviderError` with Fyers' own message |
| Days per request | Spec says 100 for intraday; a forum reply gave 100 for the *expired F&O* endpoint | chunk at `MaxDaysPerRequest` (100) | Lower `MaxDaysPerRequest`; the downloader asks a month (at most 31 days) at a time anyway |
| Rate limits | Spec: 5/second, 50/minute, 5,000/day. Forum posts report other figures (a 10,000 daily cap, shared by all API calls) | defaults 4/second, 40/minute, 4,500/day | Set the limits in `FyersOptions`; going over the per-minute limit repeatedly can block API access for the rest of the day, so keep headroom |
| History depth | Official docs (as summarised by search): intraday history only for about the last year on the standard plan | none | Older months come back as `no_data` and are reported as `NoData` |

### The timestamp guard

If Fyers' epoch is not plain UTC, every candle would land at the wrong time of day and every comparison against the opening
range would be silently wrong. So for NSE and BSE indices the parser refuses any candle that starts outside 09:00-15:30 IST
and stops with `DataCorrupt` naming the cause. A day of data shifted by the IST offset always trips this.

## Verifying it for real (about ten minutes)

1. Log in to Fyers, put the app id and today's access token in user secrets (see the README).
2. Run one small download: `orbbot download --underlying NIFTY --interval 5m --from <last week> --to <yesterday> --out data`.
3. If it works, open `data/NIFTY_5m_<month>.csv`: the first candle of a day must start at `09:15:00+05:30`.
4. Save the raw response of one call and replace `Fixtures.FiveMinuteOk` with it, so the tests pin the real shape.
5. Update the table above: change each "Not confirmed" you have now seen to "Confirmed".

## Interim access token

The Fyers login and token storage (Data Protection) are Phase 3. Until then you log in on the Fyers site yourself and give
the downloader today's token through `dotnet user-secrets` or the `Fyers__AccessToken` environment variable. Never put it in
a file in the repository. The adapter sends it only in the `Authorization` header and never logs it; a test checks that.

## Phase 3 additions: also unverified

These were written the same way as the history calls, from memory of the v3 API, with the Fyers site unreachable. Each is
parsed defensively and fails closed: a wrong assumption makes the alert say "could not be selected" or "price unavailable"
and the trade is still managed on the index. It never silently picks a wrong option.

| Item | What the adapter assumes | If it is wrong |
|---|---|---|
| Login link | `GET {base}/api/v3/generate-authcode?client_id=&redirect_uri=&response_type=code&state=` | The link will not open the Fyers login page; fix `FyersBrokerSession.BuildLoginUrl` |
| Redirect | the browser comes back to the registered redirect with `auth_code` (or `code`) and `state` | `ExtractAuthCode` finds no code and says so |
| Code exchange | `POST {base}/api/v3/validate-authcode` with JSON `grant_type`, `appIdHash`, `code`; answer has `access_token` | The login reports Fyers' own message; fix `CompleteLoginAsync` |
| `appIdHash` | SHA-256 of `appId:secretKey`, lowercase hex | Fyers refuses the code; the test pins the formula |
| Session check | `GET {base}/api/v3/profile` with `Authorization: appId:token` | A good token may look expired and prompt a needless login |
| Token lifetime | valid for the day it was issued; a token from an earlier date is never used | A token that lives longer is simply re-requested each day |
| Quotes | `GET {base}/data/quotes?symbols=` answers `d[].n` and `d[].v.lp` | `ParseLastPrice` refuses anything that is not a clear price |
| Option chain | `GET {base}/data/options-chain-v3?symbol=&strikecount=&timestamp=`; `data.expiryData[].date` (dd-MM-yyyy) and `.expiry`; `data.optionsChain[].symbol`, `.strike_price`, `.option_type` | The catalog reports `DataCorrupt` and the alert falls back to index levels |
| Nearest expiry | the first listed expiry on or after the trade date; refused if it is more than 14 days away | A guard against reading the wrong field |
| Lot and tick size | **not in the option chain**, so `GetContractAsync` refuses | Phase 5 needs the instrument master before sizing orders |
| Delta | not available, so the configured default (0.65) is used and the alert says "default" | None needed |

### Verifying the live parts safely (about fifteen minutes, on a day you are free to experiment)

1. Fill in the secrets and run `orbbot check-config`, then `orbbot login`. If the browser shows the Fyers page and the command
   ends with "login done", the login link, redirect and code exchange are right.
2. Run `orbbot login` again: "Already logged in" means the profile check is right.
3. Start the worker after market close and send `/status` from Telegram. After 09:30 on a trading day the range message
   proves the history and the 15-minute candle timing.
4. On the first signal day watch the "Option:" line of the alert. If it says "could not be selected" or "price unavailable",
   the message names the reason; paste it and the real response shape can be fixed in minutes.
5. Save one real response of each kind into the test fixtures and change "unverified" to "confirmed" in the tables above.
