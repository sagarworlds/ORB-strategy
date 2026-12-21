using OrbBot.Core.Ports;

namespace OrbBot.Notifications.Telegram;

/// <summary>Sends the bot's messages to the owner's Telegram chat (spec section 7.3).</summary>
public sealed class TelegramNotifier : INotifier
{
    private const int MaxLength = 4000;   // Telegram rejects text over 4096 characters.

    private readonly ITelegramApi _api;
    private readonly long _chatId;

    /// <summary>Creates the notifier.</summary>
    /// <param name="api">The Telegram calls.</param>
    /// <param name="options">The options; messages go only to <see cref="TelegramOptions.ChatId"/>.</param>
    public TelegramNotifier(ITelegramApi api, TelegramOptions options)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(options);
        _api = api;
        _chatId = options.ChatId;
    }

    /// <inheritdoc />
    public async Task SendAsync(Notification message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        string text = message.Text.Length <= MaxLength ? message.Text : message.Text[..MaxLength] + "…";
        try
        {
            await _api.SendMessageAsync(_chatId, text, ct).ConfigureAwait(false);
        }
        catch (TelegramApiException ex)
        {
            throw new NotificationException(ex.Message, ex);
        }
    }
}
