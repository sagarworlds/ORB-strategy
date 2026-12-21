namespace OrbBot.Application.Backtesting;

/// <summary>What to backtest.</summary>
/// <param name="From">The first date, inclusive.</param>
/// <param name="To">The last date, inclusive.</param>
/// <param name="Lots">Lots per simulated trade; Runners mode needs at least 2.</param>
public sealed record BacktestRequest(DateOnly From, DateOnly To, int Lots = 1);
