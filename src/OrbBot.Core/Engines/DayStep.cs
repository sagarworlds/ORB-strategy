namespace OrbBot.Core.Engines;

/// <summary>The result of a <see cref="DayEngine"/> call.</summary>
/// <param name="State">The day after the call.</param>
/// <param name="Events">What was decided, in order.</param>
public sealed record DayStep(DayState State, IReadOnlyList<DayEvent> Events);
