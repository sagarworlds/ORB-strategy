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
