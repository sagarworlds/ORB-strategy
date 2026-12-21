# 0003: Phase 3 (live alerts) choices

Status: proposed, for the owner to confirm or change. Section numbers refer to `docs/SPEC.md`.

## The missed-signal rule (5.3, 13)

1. **A signal is missed if the bot was not running when its check came due.** The check for a candle closing at T is due at
   T + 3 s. If the bot became ready after that, a signal completing at T is *missed*: alert, no entry, the day is over. Starting
   at 09:40:02 is in time; starting at 09:41 is not. Ready means the broker login is done as well, so a late login is a late start.
2. **Restart is not a late start.** If the journal already holds the day's trade, the bot restores it and carries on; only a
   signal with no journal record can be missed.
3. **Resuming after `/stop` counts as a late start.** A signal that completed while entries were off is missed on `/resume`.

## Restart safety (5.3)

4. **The day is rebuilt by replay.** On start, resume or re-login the bot fetches every candle closed more than one buffer ago,
   runs them through a fresh day engine and compares with the journal. Alerts carry journal keys, so nothing is sent twice.
5. **The trade is journaled before its alert is sent.** A crash between the two leaves a trade the restart finds and alerts
   late, never a trade that was alerted but forgotten.
6. **Exits and stop moves are journaled with their payload**, so a restart mid-Runners rebuilds the partial exit exactly.

## Kill switch (5.3)

7. **In alerts-only mode `/stop` stops new entries; an open trade is still watched and its exits still alerted.** The owner
   holds that trade, so silence would be worse. Exiting open positions on `/stop` belongs to Live mode (Phase 5).
8. **If the switch is still on at the cutoff the day ends with "kill switch was on, no entries today"**, not "no signal today".

## Messages beyond the templates in 7.1

9. **When the option cannot be selected or priced, the alert still goes out** with the index levels and a line saying why, and
   the trade is managed on the index (3.6 is index-only anyway).
10. **Added lines:** a "default" label on the delta when the provider gave none; T2 reached (stop moved to T1) and half-booked T1
    in Runners mode; a rejected candle; the missed signal; a kill-switch notice; a login that never came.
11. **"Month so far"** is read from the journal's closed trades, so it survives restarts and includes earlier days.

## Configuration and safety

12. **`Execution:Mode` must be `AlertsOnly`.** Paper and Live are refused with the phase they arrive in.
13. **The login code is a secret.** It is never logged or echoed; the Telegram message holding it is deleted after reading; only
    the day's token is kept, encrypted with Data Protection (the key ring is itself protected by DPAPI on Windows; on Linux it is
    a plain file under `keys/`, which is git-ignored).
14. **Only the configured Telegram chat can command the bot.** Messages from anyone else are dropped without a reply.
15. **The login listener binds to 127.0.0.1 only** and accepts one GET on the registered path.

## Structure

16. **A new `OrbBot.Composition` project** holds the hand-wiring and the configuration checks the Worker and the CLI share. It
    is not in the spec's layout; without it the two hosts would each carry the same 100 lines. It may reference anything, like a host.
17. **The Fyers option chain, not the symbol master, is the catalog.** The master's column layout could not be checked, and the
    chain gives symbols, strikes and expiries in one place. Lot and tick size are not in it, so the catalog refuses to supply
    them rather than invent them; Phase 5 needs the master.
18. **The expiry for a strike list is named in the request.** The first call only lists expiries; the second asks for one by its
    epoch, so strikes are never attached to an expiry by assumption.
19. **`CallThrottle` is shared by every Fyers client**, so history, quotes, the chain and the session check stay inside one set of limits.

## How it is tested

20. **A whole trading day runs in milliseconds** on a clock that only moves when the code is waiting on a timer. Tests 26-29 use it:
    a recorded day matches the backtester's signal and exit, a late candle is skipped and alerted, a restart mid-day sends nothing
    twice, and a late start is "missed".
21. **Not tested against the real thing:** every Fyers call, the Telegram library wrapper, the Windows keep-awake call, DPAPI,
    opening a browser, and Task Scheduler. Each has a fake-backed test of everything around it, and a manual check in
    `docs/adapters/fyers.md` or the README.
