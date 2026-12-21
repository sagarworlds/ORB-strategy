using OrbBot.Core.Domain;

namespace OrbBot.Core.Ports;

/// <summary>Listed contracts: expiries, strikes, lot sizes and tick sizes. Never hardcoded; exchanges change them.</summary>
public interface IInstrumentCatalog
{
    /// <summary>Gets the nearest weekly expiry listed on or after a trade date.</summary>
    /// <param name="underlying">The underlying.</param>
    /// <param name="tradeDate">The trade date.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The expiry date, which may be the trade date itself.</returns>
    /// <exception cref="MarketDataException">The catalog is unavailable or lists no expiry.</exception>
    Task<DateOnly> GetNearestExpiryAsync(Underlying underlying, DateOnly tradeDate, CancellationToken ct);

    /// <summary>Gets every strike listed for an expiry.</summary>
    /// <param name="underlying">The underlying.</param>
    /// <param name="expiry">The expiry.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The listed strikes, in any order.</returns>
    /// <exception cref="MarketDataException">The catalog is unavailable.</exception>
    Task<IReadOnlyList<decimal>> GetStrikesAsync(Underlying underlying, DateOnly expiry, CancellationToken ct);

    /// <summary>Gets a contract's lot size and tick size.</summary>
    /// <param name="instrument">An option instrument.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The contract.</returns>
    /// <exception cref="MarketDataException">The contract is not listed.</exception>
    Task<Contract> GetContractAsync(InstrumentRef instrument, CancellationToken ct);
}
