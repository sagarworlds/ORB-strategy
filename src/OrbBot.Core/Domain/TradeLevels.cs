namespace OrbBot.Core.Domain;

/// <summary>The stop and target levels of a trade, on the index.</summary>
/// <param name="Stop">SL, which equals the range midpoint M.</param>
/// <param name="Targets">T1, T2, T3: entry plus 1R, 2R, 3R in the trade's direction (multiples are configurable).</param>
public sealed record TradeLevels(decimal Stop, IReadOnlyList<decimal> Targets)
{
    /// <summary>Gets the first target.</summary>
    public decimal T1 => Targets[0];

    /// <summary>Gets the second target.</summary>
    public decimal T2 => Targets[1];

    /// <summary>Gets the third target.</summary>
    public decimal T3 => Targets[2];

    /// <inheritdoc />
    public bool Equals(TradeLevels? other) =>
        other is not null && Stop == other.Stop && Sequence.Equal(Targets, other.Targets);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Stop, Sequence.Hash(Targets));
}
