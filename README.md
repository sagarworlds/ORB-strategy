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
| 2 | Backtester | in review |
| 3 | Live alerts | not started |
| 4 | Paper trading | not started |
| 5 | Live orders (only when the owner asks) | not started |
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
  OrbBot.Worker/                  Generic Host for live mode.
  OrbBot.Cli/                     backtest, download, replay, login, check-config.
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
The access token is today's: log in to Fyers yourself first (the in-app login comes in Phase 3). Run a command with no
options to see its usage. Read [docs/adapters/fyers.md](docs/adapters/fyers.md) first: some Fyers API details are still
unverified.

## Holiday calendar

The bot does not run on weekends, exchange holidays or special sessions such as Muhurat trading. Holidays come from
`config/holidays.json`, which you create and update each year from the exchanges' official circulars. Copy
[config/holidays.example.json](config/holidays.example.json) for the format; it is a sample, not a real calendar.
Interpretations the engines make where the spec is silent are in [docs/decisions](docs/decisions).

## Configuration and secrets

Copy the settings you need from [config/appsettings.example.json](config/appsettings.example.json).
Secrets (Fyers keys, Telegram bot token and chat ID) go in `dotnet user-secrets` or environment
variables. Never commit them. The daily broker login stays a manual 2FA step.
