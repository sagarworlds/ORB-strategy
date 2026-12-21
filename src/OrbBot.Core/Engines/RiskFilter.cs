using OrbBot.Core.Domain;
using OrbBot.Core.Settings;

namespace OrbBot.Core.Engines;

/// <summary>
/// The skip filter of spec section 3.4. A wide stop makes the option's loss at the stop too large for the
/// reward on offer, so the signal is skipped when R exceeds the configured percentage of the entry level.
/// </summary>
public sealed class RiskFilter : IRiskFilter
{
    /// <inheritdoc />
    public RiskDecision Evaluate(Signal signal, OrbSettings settings)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(settings);

        decimal limit = signal.EntryLevel * settings.SkipRiskPercent / 100m;

        // Exactly at the limit is acceptable: the spec skips only when R is "more than" the limit.
        return signal.R > limit
            ? new RiskDecision(false, SkipReason.RiskExceedsLimit, signal.R, limit)
            : new RiskDecision(true, null, signal.R, limit);
    }
}
