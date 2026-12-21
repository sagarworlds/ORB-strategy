namespace OrbBot.Core.Domain;

/// <summary>An immutable OHLC candle. Prices are <see cref="decimal"/> so comparisons are exact.</summary>
/// <param name="Instrument">The instrument the candle describes.</param>
/// <param name="Interval">The candle length.</param>
/// <param name="Start">The candle's start time (IST).</param>
/// <param name="Open">Opening price.</param>
/// <param name="High">Highest price.</param>
/// <param name="Low">Lowest price.</param>
/// <param name="Close">Closing price.</param>
/// <param name="Volume">Traded volume, when the provider supplies it.</param>
public sealed record Candle(
    InstrumentRef Instrument,
    CandleInterval Interval,
    DateTimeOffset Start,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    long? Volume = null)
{
    /// <summary>Gets the moment the candle closes: its start plus its length.</summary>
    public DateTimeOffset CloseTime => Start + Interval.Length();
}
