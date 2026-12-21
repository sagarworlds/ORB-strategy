using OrbBot.Core.Domain;

namespace OrbBot.Core.Engines;

/// <summary>Something that happened to an open trade.</summary>
/// <param name="Time">When it happened (IST).</param>
public abstract record ExitEvent(DateTimeOffset Time);

/// <summary>The stop moved (Runners mode only).</summary>
/// <param name="Time">When it moved.</param>
/// <param name="From">The old stop level.</param>
/// <param name="To">The new stop level.</param>
/// <param name="Trigger">The target that caused the move: <see cref="ExitReason.T1"/> or <see cref="ExitReason.T2"/>.</param>
public sealed record StopMoved(DateTimeOffset Time, decimal From, decimal To, ExitReason Trigger) : ExitEvent(Time);

/// <summary>All or part of the position exited.</summary>
/// <param name="Time">When it exited.</param>
/// <param name="Fill">The exit.</param>
/// <param name="TradeClosed">True when no lots remain open.</param>
public sealed record PositionExited(DateTimeOffset Time, ExitFill Fill, bool TradeClosed) : ExitEvent(Time);

/// <summary>The result of feeding the exit engine a price or candle.</summary>
/// <param name="State">The trade after the update.</param>
/// <param name="Events">What happened, in order; empty when nothing did.</param>
public sealed record ExitStep(TradeState State, IReadOnlyList<ExitEvent> Events);
