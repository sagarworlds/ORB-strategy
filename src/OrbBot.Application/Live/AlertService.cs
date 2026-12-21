using Microsoft.Extensions.Logging;
using OrbBot.Core.Ports;

namespace OrbBot.Application.Live;

/// <summary>
/// Sends messages through <see cref="INotifier"/> with retries, and journals the outcome. A message with a key is sent at
/// most once ever, so a restart never alerts twice. A delivery failure is journaled and never blocks the trading loop.
/// </summary>
public sealed class AlertService
{
    private readonly INotifier _notifier;
    private readonly JournalWriter _journal;
    private readonly TimeProvider _clock;
    private readonly LiveOptions _options;
    private readonly ILogger<AlertService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="notifier">The channel.</param>
    /// <param name="journal">The journal writer.</param>
    /// <param name="clock">The clock, for retry waits.</param>
    /// <param name="options">Retry settings.</param>
    /// <param name="logger">Logger.</param>
    public AlertService(INotifier notifier, JournalWriter journal, TimeProvider clock, LiveOptions options, ILogger<AlertService> logger)
    {
        ArgumentNullException.ThrowIfNull(notifier);
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        _notifier = notifier;
        _journal = journal;
        _clock = clock;
        _options = options;
        _logger = logger;
    }

    /// <summary>Sends a message unless one with the same key was already delivered.</summary>
    /// <param name="day">The trading date, for the journal.</param>
    /// <param name="key">The dedupe key, unique per message.</param>
    /// <param name="message">The message.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True when the message was delivered now; false when it was already sent or could not be delivered.</returns>
    /// <exception cref="JournalException">The journal could not be read or written.</exception>
    public async Task<bool> SendOnceAsync(DateOnly day, string key, Notification message, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        string journalKey = "alert:" + key;
        if (await _journal.Journal.HasKeyAsync(journalKey, ct).ConfigureAwait(false))
        {
            return false;
        }

        if (!await DeliverAsync(day, message, ct).ConfigureAwait(false))
        {
            return false;
        }

        await _journal.WriteAsync(day, JournalKind.AlertSent, journalKey, $"{message.Kind} sent", null, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Sends a message every time it is called.</summary>
    /// <param name="day">The trading date, for the journal.</param>
    /// <param name="message">The message.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True when delivered.</returns>
    /// <exception cref="JournalException">The journal could not be written.</exception>
    public Task<bool> SendAsync(DateOnly day, Notification message, CancellationToken ct) => DeliverAsync(day, message, ct);

    private async Task<bool> DeliverAsync(DateOnly day, Notification message, CancellationToken ct)
    {
        NotificationException? last = null;
        for (int attempt = 1; attempt <= _options.NotificationAttempts; attempt++)
        {
            if (attempt > 1)
            {
                await _clock.DelayAsync(_options.NotificationRetryDelay, ct).ConfigureAwait(false);
            }

            try
            {
                await _notifier.SendAsync(message, ct).ConfigureAwait(false);
                return true;
            }
            catch (NotificationException ex)
            {
                last = ex;
                _logger.LogWarning(ex, "Sending a {Kind} message failed (attempt {Attempt} of {Max})", message.Kind, attempt, _options.NotificationAttempts);
            }
        }

        // The text is not journaled: it can carry a login link. The kind and the reason are enough to investigate.
        await _journal.WriteAsync(day, JournalKind.AlertFailed, null, $"{message.Kind} message not delivered after {_options.NotificationAttempts} attempts: {last?.Message}", null, ct).ConfigureAwait(false);
        return false;
    }
}
