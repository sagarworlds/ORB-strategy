namespace OrbBot.Core.Domain;

/// <summary>
/// The opening range: the high and low of the 09:15-09:30 15-minute candle. Fixed once that candle closes.
/// All values are exact decimals; round only for display.
/// </summary>
/// <param name="High">H, the range high.</param>
/// <param name="Low">L, the range low.</param>
public sealed record OpeningRange(decimal High, decimal Low)
{
    /// <summary>Gets M, the midpoint (H + L) / 2. It is the stop level for every trade.</summary>
    public decimal Mid => (High + Low) / 2;

    /// <summary>Gets the range width, H - L.</summary>
    public decimal Width => High - Low;

    /// <summary>Builds the range from its candle.</summary>
    /// <param name="rangeCandle">The 15-minute candle that spans the range window.</param>
    /// <returns>The range.</returns>
    public static OpeningRange FromCandle(Candle rangeCandle)
    {
        ArgumentNullException.ThrowIfNull(rangeCandle);
        return new OpeningRange(rangeCandle.High, rangeCandle.Low);
    }

    /// <summary>Classifies a close against the range.</summary>
    /// <param name="close">The candle close.</param>
    /// <returns>
    /// <see cref="RangePosition.Above"/> only when close &gt; H and <see cref="RangePosition.Below"/> only when
    /// close &lt; L. A close exactly at H or L is <see cref="RangePosition.Inside"/> (spec section 3.3).
    /// </returns>
    public RangePosition Classify(decimal close) =>
        close > High ? RangePosition.Above
        : close < Low ? RangePosition.Below
        : RangePosition.Inside;
}
