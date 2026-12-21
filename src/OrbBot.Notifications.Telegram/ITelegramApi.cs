namespace OrbBot.Notifications.Telegram;

/// <summary>One incoming message, reduced to what the bot needs.</summary>
/// <param name="UpdateId">Telegram's update number, used to acknowledge it.</param>
/// <param name="ChatId">The chat it came from.</param>
/// <param name="MessageId">The message number, so it can be deleted.</param>
/// <param name="Text">The text, or null for messages without any.</param>
public sealed record TelegramUpdate(long UpdateId, long ChatId, int MessageId, string? Text);

/// <summary>A call to Telegram failed. The message says why and carries no secret.</summary>
public sealed class TelegramApiException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The cause.</param>
    public TelegramApiException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The few Telegram calls the bot uses. Everything that decides what to do (who is allowed, which command, what to reply)
/// sits above this seam and is tested without Telegram; only the thin wrapper below it talks to the real service.
/// </summary>
public interface ITelegramApi
{
    /// <summary>Sends a text message.</summary>
    /// <param name="chatId">The chat.</param>
    /// <param name="text">The text.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that completes when Telegram accepted the message.</returns>
    /// <exception cref="TelegramApiException">Telegram could not be reached or refused the message.</exception>
    Task SendMessageAsync(long chatId, string text, CancellationToken ct);

    /// <summary>Waits for new messages (long polling).</summary>
    /// <param name="offset">The first update number wanted; earlier ones are acknowledged.</param>
    /// <param name="timeoutSeconds">How long Telegram may hold the request open waiting for messages.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The new text messages, possibly none.</returns>
    /// <exception cref="TelegramApiException">Telegram could not be reached.</exception>
    Task<IReadOnlyList<TelegramUpdate>> GetUpdatesAsync(long offset, int timeoutSeconds, CancellationToken ct);

    /// <summary>Deletes a message.</summary>
    /// <param name="chatId">The chat.</param>
    /// <param name="messageId">The message.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that completes when the delete was attempted.</returns>
    /// <exception cref="TelegramApiException">Telegram could not be reached or refused.</exception>
    Task DeleteMessageAsync(long chatId, int messageId, CancellationToken ct);
}
