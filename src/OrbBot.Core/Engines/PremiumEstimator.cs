using OrbBot.Core.Domain;

namespace OrbBot.Core.Engines;

/// <summary>
/// Approximates option premiums at index levels for alerts (spec section 3.8). A straight-line delta estimate
/// ignores gamma and time decay, so the numbers are labelled approximate and never drive exits.
/// </summary>
public static class PremiumEstimator
{
    /// <summary>Estimates the premium when the index is at a level.</summary>
    /// <param name="direction">Upside (call) or downside (put).</param>
    /// <param name="optionLtp">The option's price at entry.</param>
    /// <param name="delta">The option delta; its sign is ignored.</param>
    /// <param name="entryLevel">The index level at entry.</param>
    /// <param name="indexLevel">The index level to estimate for.</param>
    /// <returns>
    /// Call: LTP + delta x (X - entry). Put: LTP + |delta| x (entry - X). Floored at zero because a premium cannot
    /// be negative.
    /// </returns>
    public static decimal EstimateAt(Direction direction, decimal optionLtp, decimal delta, decimal entryLevel, decimal indexLevel)
    {
        decimal favourableMove = direction.Sign() * (indexLevel - entryLevel);
        return Math.Max(0m, optionLtp + (Math.Abs(delta) * favourableMove));
    }

    /// <summary>Estimates the premium at a signal's stop and targets.</summary>
    /// <param name="signal">The signal.</param>
    /// <param name="optionLtp">The option's price when the signal completed.</param>
    /// <param name="providerDelta">The provider's delta, or null if it has none.</param>
    /// <param name="defaultDelta">The delta to use when the provider has none.</param>
    /// <returns>The estimates, flagged when the default delta was used.</returns>
    public static PremiumEstimates ForSignal(Signal signal, decimal optionLtp, decimal? providerDelta, decimal defaultDelta)
    {
        ArgumentNullException.ThrowIfNull(signal);

        decimal delta = Math.Abs(providerDelta ?? defaultDelta);
        decimal[] atTargets = signal.Levels.Targets
            .Select(target => EstimateAt(signal.Direction, optionLtp, delta, signal.EntryLevel, target))
            .ToArray();

        return new PremiumEstimates(
            optionLtp,
            delta,
            providerDelta is null,
            EstimateAt(signal.Direction, optionLtp, delta, signal.EntryLevel, signal.Levels.Stop),
            atTargets);
    }
}
