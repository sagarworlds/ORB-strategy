namespace OrbBot.Core.Ports;

/// <summary>
/// An executor could not answer a question about the account, such as which positions are open. It is never used for the
/// outcome of an order: that is reported as an <see cref="Domain.OrderResult"/>, unknown included.
/// </summary>
public sealed class OrderExecutorException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What was asked and what to do about it, without any secret.</param>
    /// <param name="innerException">The underlying cause, if any.</param>
    public OrderExecutorException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
