namespace OrbBot.Core.Engines;

/// <summary>The result of feeding candles to <see cref="OrbSignalEngine"/>.</summary>
/// <param name="State">The new state for the underlying.</param>
/// <param name="Events">What was decided, in order; empty when nothing notable happened.</param>
public sealed record EngineStep(UnderlyingState State, IReadOnlyList<DayEvent> Events);
