using OrbBot.Core.Domain;
using OrbBot.Core.Ports;

namespace OrbBot.Adapters.ContractTests.Fakes;

/// <summary>An option price that follows a script of time to price, and can be switched off.</summary>
public sealed class PriceBoard : IQuoteSource
{
    private readonly TimeProvider _clock;
    private readonly Func<DateTimeOffset, decimal> _price;

    /// <summary>Creates a board.</summary>
    public PriceBoard(TimeProvider clock, Func<DateTimeOffset, decimal> price)
    {
        _clock = clock;
        _price = price;
    }

    /// <summary>Gets or sets whether price reads fail.</summary>
    public bool Down { get; set; }

    /// <summary>Gets how many times a price was read.</summary>
    public int Reads { get; private set; }

    /// <inheritdoc />
    public Task<Quote> GetQuoteAsync(InstrumentRef instrument, CancellationToken ct)
    {
        Reads++;
        if (Down)
        {
            throw new MarketDataException(MarketDataFailure.Unavailable, "feed down");
        }

        DateTimeOffset now = _clock.GetUtcNow();
        return Task.FromResult(new Quote(instrument, _price(now), now));
    }
}
