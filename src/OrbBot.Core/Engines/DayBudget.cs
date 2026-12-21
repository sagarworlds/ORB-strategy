namespace OrbBot.Core.Engines;

/// <summary>The number of trades the day allows, across all underlyings combined (spec section 3.7).</summary>
/// <param name="Max">Trades allowed.</param>
/// <param name="Used">Trades taken so far.</param>
public sealed record DayBudget(int Max, int Used)
{
    /// <summary>Gets whether another trade may be taken.</summary>
    public bool HasRoom => Used < Max;

    /// <summary>Records one trade as taken.</summary>
    /// <returns>The budget after the trade.</returns>
    public DayBudget Spend() => this with { Used = Used + 1 };
}
