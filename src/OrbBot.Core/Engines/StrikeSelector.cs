using OrbBot.Core.Domain;

namespace OrbBot.Core.Engines;

/// <summary>
/// Picks the option strike (spec section 3.1). Strikes come from the instrument catalog, so uneven spacing and
/// exchange changes are handled without any hardcoded step.
/// </summary>
public static class StrikeSelector
{
    /// <summary>Selects the in-the-money strike.</summary>
    /// <param name="direction">Upside buys a call, downside buys a put.</param>
    /// <param name="indexLevel">The index level at entry.</param>
    /// <param name="listedStrikes">Every strike the exchange lists for the chosen expiry, in any order.</param>
    /// <param name="itmDepth">1 for ITM-1, 2 for one listed strike deeper, and so on.</param>
    /// <returns>
    /// For a call, the highest listed strike strictly below the index (deeper levels step down the list). For a put,
    /// the lowest listed strike strictly above it (deeper levels step up). A strike equal to the index is at the
    /// money, not in the money, so it is never chosen.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="itmDepth"/> is below 1.</exception>
    public static StrikeSelection Select(Direction direction, decimal indexLevel, IEnumerable<decimal> listedStrikes, int itmDepth)
    {
        ArgumentNullException.ThrowIfNull(listedStrikes);
        ArgumentOutOfRangeException.ThrowIfLessThan(itmDepth, 1);

        IEnumerable<decimal> inTheMoney = direction == Direction.Upside
            ? listedStrikes.Where(s => s < indexLevel).Distinct().OrderDescending()
            : listedStrikes.Where(s => s > indexLevel).Distinct().Order();

        decimal[] candidates = inTheMoney.Take(itmDepth).ToArray();
        return candidates.Length == itmDepth
            ? new StrikeSelected(candidates[^1])
            : new StrikeUnavailable($"only {candidates.Length} listed strike(s) are in the money at {indexLevel}; ITM-{itmDepth} needs {itmDepth}");
    }
}
