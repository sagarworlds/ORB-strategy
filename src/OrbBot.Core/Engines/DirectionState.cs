namespace OrbBot.Core.Engines;

/// <summary>The signal-building state of one direction for one underlying.</summary>
/// <param name="Count">Consecutive 5-minute closes beyond the range in this direction.</param>
/// <param name="Armed">False after a skipped signal until a 5-minute close returns inside the range.</param>
public sealed record DirectionState(int Count, bool Armed)
{
    /// <summary>Gets the state at the start of the day: no closes counted and armed.</summary>
    public static DirectionState Initial { get; } = new(0, true);
}
