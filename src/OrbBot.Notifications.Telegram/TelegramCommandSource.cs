using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using OrbBot.Core.Ports;

namespace OrbBot.Notifications.Telegram;

/// <summary>
/// Reads the owner's commands from Telegram by long polling. Only messages from the configured chat are acted on; anything
/// from anyone else is dropped without a reply (spec section 7.2). A <c>/login</c> message is deleted once read, because it
/// holds a one-time login code.
/// </summary>
public sealed class TelegramCommandSource : ICommandSource
{
    private const int PollSeconds = 30;

    private readonly ITelegramApi _api;
    private readonly long _chatId;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _retryDelay;
    private readonly ILogger<TelegramCommandSource> _logger;

    /// <summary>Creates the source.</summary>
    /// <param name="api">The Telegram calls.</param>
    /// <param name="options">The options; commands are accepted only from <see cref="TelegramOptions.ChatId"/>.</param>
    /// <param name="clock">The clock, for the wait after a failure.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="retryDelay">The wait after a failed poll; null means 5 seconds.</param>
    public TelegramCommandSource(ITelegramApi api, TelegramOptions options, TimeProvider clock, ILogger<TelegramCommandSource> logger, TimeSpan? retryDelay = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);
        _api = api;
        _chatId = options.ChatId;
        _clock = clock;
        _logger = logger;
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(5);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<UserCommand> ReadAsync([EnumeratorCancellation] CancellationToken ct)
    {
        long offset = 0;
        while (!ct.IsCancellationRequested)
        {
            IReadOnlyList<TelegramUpdate> updates;
            try
            {
                updates = await _api.GetUpdatesAsync(offset, PollSeconds, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }
            catch (TelegramApiException ex)
            {
                _logger.LogWarning(ex, "Reading Telegram commands failed; trying again shortly");
                if (!await WaitToRetryAsync(ct).ConfigureAwait(false))
                {
                    yield break;
                }

                continue;
            }

            foreach (TelegramUpdate update in updates)
            {
                offset = Math.Max(offset, update.UpdateId + 1);

                if (update.ChatId != _chatId)
                {
                    // Not the owner. Say nothing back (that would confirm the bot exists) and do not log what was said.
                    _logger.LogWarning("Ignored a message from a chat that is not the configured one");
                    continue;
                }

                ParsedMessage parsed = TelegramCommandParser.Parse(update.Text);
                if (parsed.Reply is not null)
                {
                    await TryReplyAsync(parsed.Reply, ct).ConfigureAwait(false);
                }

                if (parsed.Command is LoginCommand)
                {
                    await TryDeleteAsync(update, ct).ConfigureAwait(false);
                }

                if (parsed.Command is not null)
                {
                    yield return parsed.Command;
                }
            }
        }
    }

    private async Task TryReplyAsync(string reply, CancellationToken ct)
    {
        try
        {
            await _api.SendMessageAsync(_chatId, reply, ct).ConfigureAwait(false);
        }
        catch (TelegramApiException ex)
        {
            _logger.LogWarning(ex, "Could not send a command reply");
        }
    }

    private async Task TryDeleteAsync(TelegramUpdate update, CancellationToken ct)
    {
        try
        {
            await _api.DeleteMessageAsync(update.ChatId, update.MessageId, ct).ConfigureAwait(false);
        }
        catch (TelegramApiException ex)
        {
            _logger.LogWarning(ex, "Could not delete the /login message; delete it yourself");
        }
    }

    /// <summary>Waits before the next poll. Returns false when shutdown arrived during the wait.</summary>
    private async Task<bool> WaitToRetryAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(_retryDelay, _clock, ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
