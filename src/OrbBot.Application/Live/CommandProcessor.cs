using Microsoft.Extensions.Logging;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;
using OrbBot.Core.Time;

namespace OrbBot.Application.Live;

/// <summary>
/// Handles the owner's commands (spec section 7.2): <c>/status</c>, <c>/stop</c>, <c>/resume</c> and <c>/login</c>. The
/// command source has already limited input to the configured chat. A login payload is a secret and is never logged.
/// </summary>
public sealed class CommandProcessor
{
    private readonly SessionSnapshot _snapshot;
    private readonly IKillSwitch _kill;
    private readonly IReadOnlyList<IBrokerSession> _sessions;
    private readonly SessionGate _gate;
    private readonly INotifier _notifier;
    private readonly JournalWriter _journal;
    private readonly TimeProvider _clock;
    private readonly OrbSettings _settings;
    private readonly ILogger<CommandProcessor> _logger;

    /// <summary>Creates the processor.</summary>
    /// <param name="snapshot">The latest day snapshot.</param>
    /// <param name="kill">The kill switch.</param>
    /// <param name="sessions">The broker sessions.</param>
    /// <param name="gate">The login gate, woken when a login completes.</param>
    /// <param name="notifier">Where replies go.</param>
    /// <param name="journal">The journal writer.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="settings">Strategy settings, for the entry cutoff.</param>
    /// <param name="logger">Logger.</param>
    public CommandProcessor(SessionSnapshot snapshot, IKillSwitch kill, IReadOnlyList<IBrokerSession> sessions, SessionGate gate, INotifier notifier, JournalWriter journal, TimeProvider clock, OrbSettings settings, ILogger<CommandProcessor> logger)
    {
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _kill = kill ?? throw new ArgumentNullException(nameof(kill));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Reads commands until cancelled.</summary>
    /// <param name="source">The command source.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that completes when cancelled or the source ends.</returns>
    public async Task RunAsync(ICommandSource source, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        await foreach (UserCommand command in source.ReadAsync(ct).ConfigureAwait(false))
        {
            try
            {
                await HandleAsync(command, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is JournalException or MarketDataException)
            {
                // One command failing (a locked journal, a broker outage) must not end the loop: /stop has to keep working.
                _logger.LogError(ex, "Handling a {Command} command failed", command.GetType().Name);
            }
        }
    }

    /// <summary>Handles one command and replies.</summary>
    /// <param name="command">The command.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that completes when the reply was attempted.</returns>
    public async Task HandleAsync(UserCommand command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        string reply = command switch
        {
            StatusCommand => StatusComposer.Compose(_snapshot.Current),
            StopCommand => await StopAsync(ct).ConfigureAwait(false),
            ResumeCommand => await ResumeAsync(ct).ConfigureAwait(false),
            LoginCommand login => await LoginAsync(login, ct).ConfigureAwait(false),
            _ => "Unknown command.",
        };

        await ReplyAsync(reply, ct).ConfigureAwait(false);
    }

    private async Task<string> StopAsync(CancellationToken ct)
    {
        _kill.Trigger("command /stop");
        await _journal.WriteAsync(DayOfNow(), JournalKind.KillSwitch, null, "Kill switch triggered by /stop", null, ct).ConfigureAwait(false);
        return "Kill switch on: no new entries. Send /resume to allow entries again before the cutoff.";
    }

    private async Task<string> ResumeAsync(CancellationToken ct)
    {
        TimeOnly now = Ist.TimeOf(_clock.GetUtcNow());
        if (now > _settings.EntryCutoff)
        {
            return $"Too late to resume: the entry window closed at {_settings.EntryCutoff:HH:mm}.";
        }

        bool off = _kill.Reset();
        await _journal.WriteAsync(DayOfNow(), JournalKind.KillSwitch, null, off ? "Kill switch reset by /resume" : "Resume refused: STOP file present", null, ct).ConfigureAwait(false);
        return off
            ? "Kill switch off: the bot will catch up on what closed meanwhile and watch for new entries."
            : "A STOP file is still in the working folder. Delete it, then send /resume again.";
    }

    private async Task<string> LoginAsync(LoginCommand login, CancellationToken ct)
    {
        foreach (IBrokerSession session in _sessions)
        {
            SessionStatus status = await session.GetStatusAsync(ct).ConfigureAwait(false);
            if (status is not SessionNeedsLogin)
            {
                continue;
            }

            SessionStatus result = await session.CompleteLoginAsync(login.Payload, ct).ConfigureAwait(false);
            string provider = session.ProviderName;
            _logger.LogInformation("Login attempt for {Provider} finished with {Result}", provider, result.GetType().Name);
            if (result is SessionReady)
            {
                _gate.NotifyLoginCompleted();
                return $"{session.ProviderName} login done.";
            }

            return result is SessionError error ? $"{session.ProviderName} login failed: {error.Message}" : $"{session.ProviderName} login did not complete; open the link again and send the new URL.";
        }

        return "No broker login is needed right now.";
    }

    private DateOnly DayOfNow() => Ist.DateOf(_clock.GetUtcNow());

    private async Task ReplyAsync(string reply, CancellationToken ct)
    {
        try
        {
            await _notifier.SendAsync(new Notification(NotificationKind.Info, reply), ct).ConfigureAwait(false);
        }
        catch (NotificationException ex)
        {
            // A reply that cannot be delivered must not stop the command loop.
            _logger.LogWarning(ex, "Could not deliver a command reply");
        }
    }
}
