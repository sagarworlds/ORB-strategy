using OrbBot.Core.Domain;
using OrbBot.Core.Engines;
using OrbBot.Core.Settings;

namespace OrbBot.Application.Backtesting;

/// <summary>Everything a backtest produced. Pure data; the report builder turns it into text and files.</summary>
/// <param name="Request">What was asked.</param>
/// <param name="Settings">The strategy settings that were used.</param>
/// <param name="Underlyings">The underlyings watched.</param>
/// <param name="DaysEvaluated">Trading days that were run through the engine.</param>
/// <param name="ExcludedDays">Days that were not run, with the reason.</param>
/// <param name="Signals">Every completed signal, in order.</param>
/// <param name="Trades">Simulated trades, in order.</param>
/// <param name="UnresolvedTrades">Trades that could not be resolved from the available candles; excluded from statistics.</param>
/// <param name="Rejections">Candles the engine refused, by reason.</param>
/// <param name="DataNotes">Data gaps that did not exclude a day but may matter, such as a missing range candle on one underlying.</param>
public sealed record BacktestResult(
    BacktestRequest Request,
    OrbSettings Settings,
    IReadOnlyList<Underlying> Underlyings,
    int DaysEvaluated,
    IReadOnlyList<ExcludedDay> ExcludedDays,
    IReadOnlyList<SignalRecord> Signals,
    IReadOnlyList<BacktestTrade> Trades,
    IReadOnlyList<UnresolvedTrade> UnresolvedTrades,
    IReadOnlyList<KeyValuePair<RejectReason, int>> Rejections,
    IReadOnlyList<string> DataNotes);
