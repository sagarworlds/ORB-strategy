using OrbBot.Core.Domain;

namespace OrbBot.Core.Ports;

/// <summary>Latest prices for canonical instruments. Streaming is a separate optional port; without it the app polls this.</summary>
public interface IQuoteSource
{
    /// <summary>Gets the latest quote.</summary>
    /// <param name="instrument">The canonical instrument: an index, or an option.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The quote, with a delta when the provider has one for an option.</returns>
    /// <exception cref="MarketDataException">The provider failed or has no price.</exception>
    Task<Quote> GetQuoteAsync(InstrumentRef instrument, CancellationToken ct);
}
