using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OrbBot.Composition;
using OrbBot.Core.Ports;
using OrbBot.Core.Time;
using OrbBot.Infrastructure;
using OrbBot.Infrastructure.Security;

namespace OrbBot.Worker;

/// <summary>
/// Hosts one trading day (spec section 5.1): starts the day, listens for Telegram commands and for the browser's login
/// redirect alongside it, keeps the PC awake, and exits once the daily summary is sent. If the process dies, starting it
/// again rebuilds the day from the journal.
/// </summary>
internal sealed class OrbWorker : BackgroundService
{
    private readonly IConfiguration _configuration;
    private readonly ILoggerFactory _logs;
    private readonly TimeProvider _clock;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<OrbWorker> _logger;

    public OrbWorker(IConfiguration configuration, ILoggerFactory logs, TimeProvider clock, IHostApplicationLifetime lifetime, ILogger<OrbWorker> logger)
    {
        _configuration = configuration;
        _logs = logs;
        _clock = clock;
        _lifetime = lifetime;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LoadResult<OrbConfiguration> read = OrbConfigurationReader.Read(_configuration);
        if (!read.IsSuccess)
        {
            Stop(2, read.Errors, "The configuration has problems; run 'orbbot check-config' to see them all");
            return;
        }

        LoadResult<LiveApp> built = LiveCompositionRoot.Create(read.Value!, _logs, _clock, Console.Out);
        if (!built.IsSuccess)
        {
            Stop(2, built.Errors, "The bot could not be assembled");
            return;
        }

        using LiveApp app = built.Value!;
        using IDisposable awake = app.KeepAwake.Begin();
        using var helpers = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        Task commands = RunCommandsAsync(app, helpers.Token);
        Task logins = RunLoginListenerAsync(app, helpers.Token);

        try
        {
            await OpenBrowserIfLoginNeededAsync(app, stoppingToken).ConfigureAwait(false);
            await app.Session.RunDayAsync(Ist.DateOf(_clock.GetUtcNow()), stoppingToken).ConfigureAwait(false);
        }
        catch (JournalException ex)
        {
            // Without the journal the bot cannot promise "no duplicate alerts", so it stops and says so.
            _logger.LogCritical(ex, "The journal failed; stopping");
            Environment.ExitCode = 1;
            await TryTellOwnerAsync(app, "The bot stopped: the journal could not be read or written. Check the data folder, then start it again; it will pick up where it left off.").ConfigureAwait(false);
        }
        finally
        {
            await helpers.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(commands, logins).ConfigureAwait(false);
        }

        _lifetime.StopApplication();
    }

    private void Stop(int exitCode, IReadOnlyList<string> problems, string headline)
    {
        _logger.LogError("{Headline}", headline);
        foreach (string problem in problems)
        {
            _logger.LogError("{Problem}", problem);
        }

        Environment.ExitCode = exitCode;
        _lifetime.StopApplication();
    }

    private async Task RunCommandsAsync(LiveApp app, CancellationToken ct)
    {
        if (app.CommandSource is null)
        {
            return;
        }

        try
        {
            await app.Commands.RunAsync(app.CommandSource, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("The command listener stopped");
        }
    }

    private async Task RunLoginListenerAsync(LiveApp app, CancellationToken ct)
    {
        if (app.LoginListener is null)
        {
            return;
        }

        try
        {
            app.LoginListener.Start();
        }
        catch (IOException ex)
        {
            _logger.LogWarning("{Reason} Use /login from Telegram instead.", ex.Message);
            return;
        }

        try
        {
            await foreach (string callback in app.LoginListener.ListenAsync(ct).ConfigureAwait(false))
            {
                // The same path as /login from the phone: finish the login, wake the gate, tell the owner.
                await app.Commands.HandleAsync(new LoginCommand(callback), ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("The login listener stopped");
        }
    }

    private async Task OpenBrowserIfLoginNeededAsync(LiveApp app, CancellationToken ct)
    {
        if (!app.Config.OpenBrowser)
        {
            return;
        }

        foreach (IBrokerSession session in app.BrokerSessions)
        {
            if (await session.GetStatusAsync(ct).ConfigureAwait(false) is SessionNeedsLogin login)
            {
                string provider = session.ProviderName;
                bool opened = BrowserLauncher.TryOpen(login.LoginUrl);
                _logger.LogInformation("{Provider} needs a login; {Outcome}", provider, opened ? "opened your browser" : "could not open a browser, use the link in the message");
            }
        }
    }

    private async Task TryTellOwnerAsync(LiveApp app, string text)
    {
        try
        {
            await app.Notifier.SendAsync(new Notification(NotificationKind.Warning, text), CancellationToken.None).ConfigureAwait(false);
        }
        catch (NotificationException ex)
        {
            _logger.LogWarning(ex, "Could not tell the owner that the bot stopped");
        }
    }
}
