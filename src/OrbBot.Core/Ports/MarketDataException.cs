namespace OrbBot.Core.Ports;

/// <summary>
/// A market data source could not deliver. The message says what was asked and what to do about it; the
/// <see cref="Failure"/> kind lets callers decide whether to retry, alert or stop.
/// </summary>
public sealed class MarketDataException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="failure">What kind of failure it was.</param>
    /// <param name="message">An actionable description with context such as the instrument and range.</param>
    /// <param name="innerException">The underlying cause, if any.</param>
    public MarketDataException(MarketDataFailure failure, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Failure = failure;
    }

    /// <summary>Gets what kind of failure it was.</summary>
    public MarketDataFailure Failure { get; }
}
