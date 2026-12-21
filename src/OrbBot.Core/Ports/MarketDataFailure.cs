namespace OrbBot.Core.Ports;

/// <summary>The kinds of failure a market data source can report, so callers can react without parsing messages.</summary>
public enum MarketDataFailure
{
    /// <summary>The broker session is missing or expired; the owner must log in.</summary>
    LoginRequired,

    /// <summary>The provider's rate limit was hit, even after waiting and retrying.</summary>
    RateLimited,

    /// <summary>The request itself is wrong: unsupported instrument, interval or range.</summary>
    InvalidRequest,

    /// <summary>The provider answered with an error.</summary>
    ProviderError,

    /// <summary>The provider or the storage could not be reached.</summary>
    Unavailable,

    /// <summary>The data came back but is not trustworthy (malformed, inconsistent, out of order).</summary>
    DataCorrupt,
}
