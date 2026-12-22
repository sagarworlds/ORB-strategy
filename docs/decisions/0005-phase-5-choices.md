# 0005: Phase 5 (live orders) choices

Status: proposed, for the owner to confirm or change. Section numbers refer to `docs/SPEC.md`. Nothing here changes a rule in
section 3.

## Not done

1. **No broker places real orders.** Spec 4.5 says the Dhan executor is built from the official DhanHQ API docs. They could not be
   reached while this was written. Dhan's Python SDK on PyPI shows the request shapes but not the order status values or the
   instrument list's columns, and guessing those with real money at stake would break "never guess missing data".
   `Execution:Mode=Live` is therefore always refused.
2. **Acceptance is not met.** Test 34 passes; 35 and 36 passed in Phase 4. The supervised 1-lot live trade needs the adapter, and is
   the owner's to do.
3. **The optional public-IP check** (the machine's address matches `Execution:StaticIp`) is not built.
4. No real paper week had run when this was written.

## Gate (8, test 34)

5. `ORBBOT_ENABLE_LIVE_ORDERS` is read from the process environment only, never from a settings file.
6. `Execution:StaticIp` must be a public address written in full.

## Protective stop (8)

7. **A sell stop-limit**, since exchanges do not take stop-market orders for options. Trigger = estimated premium at the index
   stop, less `ProtectiveStopBufferPercent`; limit = trigger less `ProtectiveStopLimitPercent`; both rounded down to the tick.
   **Neither has a default**: the spec gives none and each changes when you are sold out.
8. The estimate is the alert's: option price at entry + delta x index move, kept in the journal so a restart gets the same number.
9. It is replaced after a part exit and when the index stop moves, and **cancelled before every sale by the bot**. If the cancel
   cannot be confirmed the bot does not sell, because two resting sells could leave the account short.
10. A refused stop is reported once and not retried at the same size and price. The bot still manages the exit.

## Never short (8)

11. Before any sale the broker's positions are read; the bot sells the smaller of what it bought and what the broker shows. If they
    cannot be read, it sells nothing. A long option that stays open can lose its premium; a short one can lose far more.
12. **An order with no answer is never sent again.** It is written to the journal before it is sent, then looked up by the bot's
    id. While it is unaccounted for, orders halt.
13. In the real account only the bot's missing positions halt it; your own other positions are ignored.
14. **The 15:15 exit and the kill switch sell even with no index price**, since "flat by 15:15" must not depend on the feed.
15. An exit recorded before a crash is sold after the restart, in paper mode too.

## To confirm with the adapter

16. A fill lower than ordered is taken as that many lots; the adapter must cancel the rest before reporting it.
17. Exits are market orders in the port. Where the broker refuses market orders from an API, the adapter must send a marketable
    limit instead.
18. Order id length and characters (`ORB-20261222-SENSEX-0940-SELL0-R1` is 33), rate limits and the lot sizes in Dhan's
    instrument list.
