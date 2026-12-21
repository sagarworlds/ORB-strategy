using OrbBot.Core.Domain;
using OrbBot.Core.Engines;

namespace OrbBot.Application.Backtesting;

/// <summary>Which candles exit simulation used for a trade (spec section 6: 1-minute where available, else 5-minute).</summary>
public enum ExitGranularity
{
    /// <summary>1-minute candles.</summary>
    OneMinute,

    /// <summary>5-minute candles; coarser, so a stop and a target in one candle are resolved as a stop.</summary>
    FiveMinute,
}

/// <summary>Why a calendar day was not evaluated.</summary>
public enum ExcludedReason
{
    /// <summary>Saturday or Sunday.</summary>
    Weekend,

    /// <summary>A weekday on which no watched exchange trades (holiday or special session).</summary>
    Holiday,

    /// <summary>A trading day with no opening range candle for any watched underlying.</summary>
    NoData,
}

/// <summary>What became of a completed signal.</summary>
public enum SignalOutcome
{
    /// <summary>It passed the filter and was traded.</summary>
    Taken,

    /// <summary>The risk filter skipped it.</summary>
    Skipped,

    /// <summary>It completed on the same close as the winning signal on another underlying.</summary>
    Superseded,
}

/// <summary>A day that was not evaluated.</summary>
/// <param name="Date">The date.</param>
/// <param name="Reason">Why.</param>
public sealed record ExcludedDay(DateOnly Date, ExcludedReason Reason);

/// <summary>A completed signal and what happened to it.</summary>
/// <param name="Date">The trading date.</param>
/// <param name="Underlying">The underlying.</param>
/// <param name="Direction">The breakout direction.</param>
/// <param name="CompletedAt">When it completed.</param>
/// <param name="Entry">The entry level.</param>
/// <param name="R">The risk unit in index points.</param>
/// <param name="Stop">The stop level.</param>
/// <param name="Outcome">What became of it.</param>
/// <param name="SkipReason">Why the risk filter skipped it; null otherwise.</param>
/// <param name="Detail">Why, for skipped and superseded signals.</param>
public sealed record SignalRecord(
    DateOnly Date,
    Underlying Underlying,
    Direction Direction,
    DateTimeOffset CompletedAt,
    decimal Entry,
    decimal R,
    decimal Stop,
    SignalOutcome Outcome,
    SkipReason? SkipReason,
    string Detail);

/// <summary>One simulated trade.</summary>
/// <param name="Date">The trading date.</param>
/// <param name="Signal">The signal that was traded.</param>
/// <param name="Lots">Lots simulated.</param>
/// <param name="ExitReason">Why the last lots exited.</param>
/// <param name="ExitTime">When the last lots exited.</param>
/// <param name="ExitLevel">The index level of the last exit.</param>
/// <param name="ResultInR">The lot-weighted result in R.</param>
/// <param name="Granularity">The candles the exit was simulated on.</param>
public sealed record BacktestTrade(
    DateOnly Date,
    Signal Signal,
    int Lots,
    ExitReason ExitReason,
    DateTimeOffset ExitTime,
    decimal ExitLevel,
    decimal ResultInR,
    ExitGranularity Granularity);

/// <summary>A trade that could not be resolved because exit candles ran out before the time exit.</summary>
/// <param name="Date">The trading date.</param>
/// <param name="Signal">The signal that was traded.</param>
public sealed record UnresolvedTrade(DateOnly Date, Signal Signal);
