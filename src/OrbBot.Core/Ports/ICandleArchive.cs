using OrbBot.Core.Domain;

namespace OrbBot.Core.Ports;

/// <summary>Stores downloaded candles, one unit per instrument, interval and month, so downloads can resume.</summary>
public interface ICandleArchive
{
    /// <summary>Checks whether a complete month is stored.</summary>
    /// <param name="instrument">The instrument.</param>
    /// <param name="interval">The candle length.</param>
    /// <param name="month">The month.</param>
    /// <returns>True when a month was stored in full.</returns>
    bool HasMonth(InstrumentRef instrument, CandleInterval interval, MonthRef month);

    /// <summary>Stores a month, replacing any earlier copy. The month appears only once it is fully written.</summary>
    /// <param name="instrument">The instrument.</param>
    /// <param name="interval">The candle length.</param>
    /// <param name="month">The month.</param>
    /// <param name="candles">The month's candles, strictly ascending and all inside the month.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that completes when the month is stored.</returns>
    /// <exception cref="MarketDataException">The candles are not trustworthy or the store cannot be written.</exception>
    Task WriteMonthAsync(InstrumentRef instrument, CandleInterval interval, MonthRef month, IReadOnlyList<Candle> candles, CancellationToken ct);
}
