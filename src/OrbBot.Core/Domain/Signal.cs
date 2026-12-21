using OrbBot.Core.Time;

namespace OrbBot.Core.Domain;

/// <summary>A completed breakout signal with its entry and levels.</summary>
/// <param name="Underlying">The underlying that broke out.</param>
/// <param name="Direction">Upside (buy CE) or downside (buy PE).</param>
/// <param name="CompletedAt">The close time of the candle that completed the signal; this is the entry time.</param>
/// <param name="EntryLevel">The index close of the completing candle.</param>
/// <param name="Reasons">Every path that completed at this close; both when a 5- and a 15-minute candle agree.</param>
/// <param name="Range">The opening range in force.</param>
/// <param name="R">The risk unit, |entry - M|.</param>
/// <param name="Levels">Stop and targets.</param>
public sealed record Signal(
    Underlying Underlying,
    Direction Direction,
    DateTimeOffset CompletedAt,
    decimal EntryLevel,
    IReadOnlyList<TriggerReason> Reasons,
    OpeningRange Range,
    decimal R,
    TradeLevels Levels)
{
    /// <summary>Builds a signal and derives R and the levels from the entry and the range (spec section 3.5).</summary>
    /// <param name="underlying">The underlying that broke out.</param>
    /// <param name="direction">The breakout direction.</param>
    /// <param name="completedAt">The close time of the completing candle.</param>
    /// <param name="entryLevel">The completing candle's close.</param>
    /// <param name="reasons">The paths that completed the signal.</param>
    /// <param name="range">The opening range.</param>
    /// <param name="targetMultiples">The R multiples of T1, T2 and T3.</param>
    /// <returns>The signal.</returns>
    /// <exception cref="ArgumentException">The entry equals the midpoint, which leaves no risk unit.</exception>
    public static Signal Create(
        Underlying underlying,
        Direction direction,
        DateTimeOffset completedAt,
        decimal entryLevel,
        IReadOnlyList<TriggerReason> reasons,
        OpeningRange range,
        IReadOnlyList<decimal> targetMultiples)
    {
        ArgumentNullException.ThrowIfNull(underlying);
        ArgumentNullException.ThrowIfNull(reasons);
        ArgumentNullException.ThrowIfNull(range);
        ArgumentNullException.ThrowIfNull(targetMultiples);

        decimal risk = Math.Abs(entryLevel - range.Mid);
        if (risk == 0)
        {
            throw new ArgumentException("Entry equals the range midpoint, so R is zero.", nameof(entryLevel));
        }

        int sign = direction.Sign();
        decimal[] targets = targetMultiples.Select(multiple => entryLevel + (sign * multiple * risk)).ToArray();
        return new Signal(underlying, direction, Ist.ToIst(completedAt), entryLevel, reasons, range, risk, new TradeLevels(range.Mid, targets));
    }

    /// <summary>Converts an index level into a result in R for this trade.</summary>
    /// <param name="level">An index level.</param>
    /// <returns>Favourable distance from entry in units of R: positive is a gain, negative a loss.</returns>
    public decimal ResultInR(decimal level) => Direction.Sign() * (level - EntryLevel) / R;


    /// <inheritdoc />
    public bool Equals(Signal? other) =>
        other is not null
        && Underlying == other.Underlying
        && Direction == other.Direction
        && CompletedAt == other.CompletedAt
        && EntryLevel == other.EntryLevel
        && Sequence.Equal(Reasons, other.Reasons)
        && Range == other.Range
        && R == other.R
        && Levels == other.Levels;

    /// <inheritdoc />
    public override int GetHashCode() =>
        HashCode.Combine(Underlying, Direction, CompletedAt, EntryLevel, Sequence.Hash(Reasons), Range, Levels);
}
