namespace OrbBot.Core.Domain;

/// <summary>
/// Approximate option premiums at the trade's key index levels. These are for alerts only and are never
/// used for exit decisions; exits are index-based (spec section 3.8).
/// </summary>
/// <param name="OptionLtp">The option's last traded price when the signal completed.</param>
/// <param name="Delta">The absolute delta used.</param>
/// <param name="DeltaIsDefault">True when the provider had no delta and the configured default was used.</param>
/// <param name="AtStop">Estimated premium at the stop.</param>
/// <param name="AtTargets">Estimated premium at each target.</param>
public sealed record PremiumEstimates(
    decimal OptionLtp,
    decimal Delta,
    bool DeltaIsDefault,
    decimal AtStop,
    IReadOnlyList<decimal> AtTargets)
{
    /// <inheritdoc />
    public bool Equals(PremiumEstimates? other) =>
        other is not null
        && OptionLtp == other.OptionLtp
        && Delta == other.Delta
        && DeltaIsDefault == other.DeltaIsDefault
        && AtStop == other.AtStop
        && Sequence.Equal(AtTargets, other.AtTargets);

    /// <inheritdoc />
    public override int GetHashCode() =>
        HashCode.Combine(OptionLtp, Delta, DeltaIsDefault, AtStop, Sequence.Hash(AtTargets));
}
