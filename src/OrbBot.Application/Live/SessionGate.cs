using Microsoft.Extensions.Logging;
using OrbBot.Core.Ports;

namespace OrbBot.Application.Live;

/// <summary>
/// Checks that every broker session is logged in before the day starts. If a login is needed it sends the link and keeps
/// checking every two minutes (spec section 5.1). The login itself is always the owner's manual step.
/// </summary>
public sealed class SessionGate
{
    private readonly IReadOnlyList<IBrokerSession> _sessions;
    private readonly AlertService _alerts;
    private readonly TimeProvider _clock;
    private readonly LiveOptions _options;
    private readonly ILogger<SessionGate> _logger;
    private TaskCompletionSource _loginCompleted = NewSignal();

    /// <summary>Creates the gate.</summary>
    /// <param name="sessions">The distinct broker sessions in use; may be empty when no broker needs a login.</param>
    /// <param name="alerts">Where login links go.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="options">Timing settings.</param>
    /// <param name="logger">Logger.</param>
    public SessionGate(IReadOnlyList<IBrokerSession> sessions, AlertService alerts, TimeProvider clock, LiveOptions options, ILogger<SessionGate> logger)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(alerts);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        _sessions = sessions;
        _alerts = alerts;
        _clock = clock;
        _options = options;
        _logger = logger;
    }

    /// <summary>Wakes the gate when a login was just completed, instead of waiting for the next check.</summary>
    public void NotifyLoginCompleted() => Interlocked.Exchange(ref _loginCompleted, NewSignal()).TrySetResult();

    /// <summary>Waits until every session is ready.</summary>
    /// <param name="day">The trading date.</param>
    /// <param name="giveUpAt">When to stop waiting; entries are no longer possible after the cutoff.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True when every session is ready; false when the time ran out first.</returns>
    public async Task<bool> EnsureReadyAsync(DateOnly day, DateTimeOffset giveUpAt, CancellationToken ct)
    {
        var told = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            Task wake = _loginCompleted.Task;
            bool allReady = true;
            foreach (IBrokerSession session in _sessions)
            {
                SessionStatus status = await StatusOfAsync(session, ct).ConfigureAwait(false);
                switch (status)
                {
                    case SessionReady:
                        break;
                    case SessionNeedsLogin login:
                        allReady = false;
                        if (told.Add("login:" + session.ProviderName))
                        {
                            await _alerts.SendAsync(day, new Notification(NotificationKind.LoginNeeded, AlertComposer.LoginNeeded(session.ProviderName, login.LoginUrl)), ct).ConfigureAwait(false);
                        }

                        break;
                    case SessionError error:
                        allReady = false;
                        if (told.Add("error:" + session.ProviderName))
                        {
                            await _alerts.SendAsync(day, new Notification(NotificationKind.Warning, $"{session.ProviderName} session problem: {error.Message}"), ct).ConfigureAwait(false);
                        }

                        break;
                }
            }

            if (allReady)
            {
                return true;
            }

            DateTimeOffset now = _clock.GetUtcNow();
            if (now >= giveUpAt)
            {
                await _alerts.SendAsync(day, new Notification(NotificationKind.Warning, "Still not logged in at the entry cutoff · no entries today"), ct).ConfigureAwait(false);
                return false;
            }

            TimeSpan wait = giveUpAt - now < _options.LoginPollInterval ? giveUpAt - now : _options.LoginPollInterval;

            // Cancel the delay when a login wakes us, so its timer does not linger.
            using var delayCancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task delay = _clock.DelayAsync(wait, delayCancel.Token);
            await Task.WhenAny(delay, wake).ConfigureAwait(false);
            await delayCancel.CancelAsync().ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }
    }

    private async Task<SessionStatus> StatusOfAsync(IBrokerSession session, CancellationToken ct)
    {
        try
        {
            return await session.GetStatusAsync(ct).ConfigureAwait(false);
        }
        catch (MarketDataException ex)
        {
            string provider = session.ProviderName;
            _logger.LogWarning(ex, "Checking the {Provider} session failed", provider);
            return new SessionError(ex.Message);
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
