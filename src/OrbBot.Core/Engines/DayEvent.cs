using OrbBot.Core.Domain;

namespace OrbBot.Core.Engines;

/// <summary>Something notable the engines decided. The journal records them all; the alert composer picks some.</summary>
public abstract record DayEvent;

/// <summary>An opening range became final.</summary>
/// <param name="Underlying">The underlying.</param>
/// <param name="Range">The range.</param>
/// <param name="At">When the range candle closed.</param>
public sealed record RangeFixed(Underlying Underlying, OpeningRange Range, DateTimeOffset At) : DayEvent;

/// <summary>A signal completed and passed the risk filter. This is the trade.</summary>
/// <param name="Signal">The signal.</param>
public sealed record SignalAccepted(Signal Signal) : DayEvent;

/// <summary>A signal completed but the risk filter skipped it. Journaled, never alerted.</summary>
/// <param name="Signal">The signal.</param>
/// <param name="Decision">The filter's verdict.</param>
public sealed record SignalSkipped(Signal Signal, RiskDecision Decision) : DayEvent;

/// <summary>A signal completed on the same close as a winning signal on another underlying (spec section 3.7).</summary>
/// <param name="Signal">The losing signal.</param>
/// <param name="Winner">The underlying that took the day's trade.</param>
public sealed record SignalSuperseded(Signal Signal, Underlying Winner) : DayEvent;

/// <summary>A candle was refused. The orchestrator journals it and alerts.</summary>
/// <param name="Candle">The candle.</param>
/// <param name="Reason">Why it was refused.</param>
/// <param name="Detail">A human-readable explanation.</param>
public sealed record CandleRejected(Candle Candle, RejectReason Reason, string Detail) : DayEvent;

/// <summary>The entry window closed without a trade (spec section 3.7). Emitted at most once per day.</summary>
/// <param name="Date">The trading date.</param>
public sealed record NoTradeToday(DateOnly Date) : DayEvent;
