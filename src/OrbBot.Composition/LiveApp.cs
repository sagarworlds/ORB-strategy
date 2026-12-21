using OrbBot.Application.Execution;
using OrbBot.Application.Live;
using OrbBot.Core.Ports;
using OrbBot.Infrastructure.Journal;
using OrbBot.Infrastructure.Security;

namespace OrbBot.Composition;

/// <summary>The wired-up bot: everything a host needs to run a day, log in, answer commands and keep the PC awake.</summary>
public sealed class LiveApp : IDisposable
{
    private readonly HttpClient _http;
    private readonly SqliteTradeJournal _journal;

    internal LiveApp(
        OrbConfiguration config,
        LiveSession session,
        IExecutionGateway gateway,
        CommandProcessor commands,
        ICommandSource? commandSource,
        IReadOnlyList<IBrokerSession> brokerSessions,
        SessionGate gate,
        LoginCallbackListener? loginListener,
        IKeepAwake keepAwake,
        INotifier notifier,
        SessionSnapshot snapshot,
        IAccessTokenStore tokens,
        SqliteTradeJournal journal,
        HttpClient http)
    {
        Config = config;
        Session = session;
        Gateway = gateway;
        Commands = commands;
        CommandSource = commandSource;
        BrokerSessions = brokerSessions;
        Gate = gate;
        LoginListener = loginListener;
        KeepAwake = keepAwake;
        Notifier = notifier;
        Snapshot = snapshot;
        Tokens = tokens;
        _journal = journal;
        _http = http;
    }

    /// <summary>Gets the validated configuration.</summary>
    public OrbConfiguration Config { get; }

    /// <summary>Gets the live session that runs one trading day.</summary>
    public LiveSession Session { get; }

    /// <summary>Gets order handling: a no-op in alerts-only mode, simulated orders in paper mode.</summary>
    public IExecutionGateway Gateway { get; }

    /// <summary>Gets the handler for the owner's commands.</summary>
    public CommandProcessor Commands { get; }

    /// <summary>Gets where commands come from; null when no command channel is configured.</summary>
    public ICommandSource? CommandSource { get; }

    /// <summary>Gets the broker sessions that need a daily login.</summary>
    public IReadOnlyList<IBrokerSession> BrokerSessions { get; }

    /// <summary>Gets the login gate, woken when a login completes.</summary>
    public SessionGate Gate { get; }

    /// <summary>Gets the listener that catches the broker's redirect on this PC; null when no broker login is used.</summary>
    public LoginCallbackListener? LoginListener { get; }

    /// <summary>Gets the keep-awake for this platform.</summary>
    public IKeepAwake KeepAwake { get; }

    /// <summary>Gets the notifier that sends to every configured channel.</summary>
    public INotifier Notifier { get; }

    /// <summary>Gets the status snapshot shown by <c>/status</c>.</summary>
    public SessionSnapshot Snapshot { get; }

    /// <summary>Gets the encrypted token store.</summary>
    public IAccessTokenStore Tokens { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        LoginListener?.Dispose();
        _journal.Dispose();
        _http.Dispose();
    }
}
