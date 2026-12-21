using global::Telegram.Bot;
using global::Telegram.Bot.Exceptions;
using global::Telegram.Bot.Types;
using global::Telegram.Bot.Types.Enums;

namespace OrbBot.Notifications.Telegram;

/// <summary>
/// The real Telegram calls, through the <c>Telegram.Bot</c> library. It only translates: library exceptions become
/// <see cref="TelegramApiException"/>, updates become <see cref="TelegramUpdate"/>. It has no decisions to test.
/// </summary>
public sealed class TelegramBotApi : ITelegramApi
{
    private readonly TelegramBotClient _client;

    /// <summary>Creates the wrapper.</summary>
    /// <param name="options">Validated options.</param>
    /// <param name="http">An HTTP client for tests or proxies; null uses the library's own.</param>
    public TelegramBotApi(TelegramOptions options, HttpClient? http = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _client = new TelegramBotClient(options.BotToken, http);
    }

    /// <inheritdoc />
    public async Task SendMessageAsync(long chatId, string text, CancellationToken ct)
    {
        try
        {
            await _client.SendMessage(chatId, text, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTransportFailure(ex, ct))
        {
            throw new TelegramApiException($"Telegram refused or could not receive a message: {Describe(ex)}", ex);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TelegramUpdate>> GetUpdatesAsync(long offset, int timeoutSeconds, CancellationToken ct)
    {
        try
        {
            Update[] updates = await _client
                .GetUpdates(offset: checked((int)offset), timeout: timeoutSeconds, allowedUpdates: [UpdateType.Message], cancellationToken: ct)
                .ConfigureAwait(false);

            return updates
                .Where(u => u.Message is not null)
                .Select(u => new TelegramUpdate(u.Id, u.Message!.Chat.Id, u.Message.Id, u.Message.Text))
                .ToArray();
        }
        catch (Exception ex) when (IsTransportFailure(ex, ct))
        {
            throw new TelegramApiException($"Could not read messages from Telegram: {Describe(ex)}", ex);
        }
    }

    /// <inheritdoc />
    public async Task DeleteMessageAsync(long chatId, int messageId, CancellationToken ct)
    {
        try
        {
            await _client.DeleteMessage(chatId, messageId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTransportFailure(ex, ct))
        {
            throw new TelegramApiException($"Could not delete a Telegram message: {Describe(ex)}", ex);
        }
    }

    private static bool IsTransportFailure(Exception ex, CancellationToken ct) =>
        ex is ApiRequestException or RequestException or HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested);

    // The library's messages describe the failure; none of them includes the token.
    private static string Describe(Exception ex) => ex.Message;
}
