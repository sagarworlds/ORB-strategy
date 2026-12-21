using OrbBot.Core.Domain;

namespace OrbBot.Core.Ports;

/// <summary>
/// Historical candles for a canonical instrument. Adapters own symbol mapping, rate limiting and retries.
/// Streaming and quotes are separate, optional ports, so a source that cannot offer them (such as CSV files)
/// is not forced to.
/// </summary>
public interface ICandleSource
{
    /// <summary>Gets candles in a time window.</summary>
    /// <param name="instrument">The canonical instrument.</param>
    /// <param name="interval">The candle length.</param>
    /// <param name="fromInclusive">Start of the window; a candle starting exactly here is included.</param>
    /// <param name="toExclusive">End of the window; a candle starting exactly here is excluded.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>
    /// Candles that start inside the window, strictly ascending by start with no duplicates, every start expressed
    /// in IST (+05:30). Empty when the source has none; gaps are never filled.
    /// </returns>
    /// <exception cref="MarketDataException">The source failed or returned untrustworthy data.</exception>
    Task<IReadOnlyList<Candle>> GetCandlesAsync(
        InstrumentRef instrument,
        CandleInterval interval,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive,
        CancellationToken ct);
}
