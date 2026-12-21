namespace OrbBot.Core.Ports;

/// <summary>What a message is about, so a channel can format or route it.</summary>
public enum NotificationKind
{
    /// <summary>The bot started for the day.</summary>
    Startup,

    /// <summary>A broker login is needed.</summary>
    LoginNeeded,

    /// <summary>The opening range was fixed.</summary>
    Range,

    /// <summary>A trade setup completed.</summary>
    Signal,

    /// <summary>A stop, target or time exit.</summary>
    Exit,

    /// <summary>The entry window closed without a trade.</summary>
    NoTrade,

    /// <summary>The end-of-day summary.</summary>
    Summary,

    /// <summary>Something needs attention: late data, a stale feed, a failure.</summary>
    Warning,

    /// <summary>A reply to a command, or other plain information.</summary>
    Info,
}

/// <summary>A message to the owner. The text is already composed; channels only deliver it.</summary>
/// <param name="Kind">What it is about.</param>
/// <param name="Text">Plain text.</param>
public sealed record Notification(NotificationKind Kind, string Text);

/// <summary>Delivers messages to the owner. Failures throw <see cref="NotificationException"/> so callers can retry and journal.</summary>
public interface INotifier
{
    /// <summary>Sends a message.</summary>
    /// <param name="message">The message.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that completes when the channel accepted the message.</returns>
    /// <exception cref="NotificationException">The channel could not deliver it.</exception>
    Task SendAsync(Notification message, CancellationToken ct);
}

/// <summary>A message could not be delivered. It never blocks the trading loop; it is retried and journaled.</summary>
public sealed class NotificationException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The cause.</param>
    public NotificationException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
