using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using OrbBot.Composition;
using OrbBot.Core.Ports;
using OrbBot.Infrastructure;
using OrbBot.Infrastructure.Security;

namespace OrbBot.Cli.Commands;

/// <summary>
/// <c>orbbot login</c>: the daily broker login from the PC (spec section 4.5). It prints the login link, opens your browser, catches
/// the redirect on 127.0.0.1 and stores today's token encrypted. Your password only ever goes to the broker's own page.
/// </summary>
internal static class LoginCommand
{
    public const string Usage = """
        orbbot login [options]
          --no-browser         print the link but do not open the browser
          --paste              instead of listening on this PC, ask for the redirected URL to be pasted
          --wait-minutes N     how long to wait for the login; default 5
          --config FILE        settings file; default config/appsettings.json
          --log-dir DIR        where log files go; default logs
        """;

    public static async Task<int> RunAsync(IReadOnlyList<string> args, CliEnvironment env, CancellationToken ct)
    {
        CliOptions options = CliOptions.Parse(args, ["wait-minutes", "config", "log-dir"], ["no-browser", "paste"]);
        var errors = new List<string>(options.Errors);
        int waitMinutes = 5;
        if (options.Get("wait-minutes") is { } text && (!int.TryParse(text, out waitMinutes) || waitMinutes < 1))
        {
            errors.Add($"--wait-minutes '{text}' must be a whole number of minutes, 1 or more.");
        }

        IConfiguration configuration = CliContext.LoadConfiguration(options.Get("config"));
        LoadResult<OrbConfiguration> read = OrbConfigurationReader.Read(configuration);
        errors.AddRange(read.Errors);
        if (errors.Count > 0 || read.Value is null)
        {
            foreach (string error in errors)
            {
                env.Error.WriteLine(error);
            }

            env.Error.WriteLine(Usage);
            return ExitCodes.Usage;
        }

        OrbConfiguration config = read.Value;
        using ILoggerFactory logging = CliContext.CreateLogging(options.Get("log-dir"));
        using LoginKit kit = LoginKit.Create(config.Fyers, config.KeyDirectory, config.TokenDirectory, logging, env.Clock, new CompositionOverrides(env.HttpHandler));

        SessionStatus status = await kit.Session.GetStatusAsync(ct).ConfigureAwait(false);
        switch (status)
        {
            case SessionReady:
                env.Out.WriteLine($"Already logged in to {kit.Session.ProviderName} for today.");
                return ExitCodes.Success;

            case SessionError error:
                env.Error.WriteLine($"Could not check the {kit.Session.ProviderName} session: {error.Message}");
                return ExitCodes.Failure;

            case SessionNeedsLogin login:
                return await LogInAsync(kit, login, options, waitMinutes, env, ct).ConfigureAwait(false);

            default:
                return ExitCodes.Failure;
        }
    }

    private static async Task<int> LogInAsync(LoginKit kit, SessionNeedsLogin login, CliOptions options, int waitMinutes, CliEnvironment env, CancellationToken ct)
    {
        string provider = kit.Session.ProviderName;
        string? callback;

        if (options.Has("paste"))
        {
            env.Out.WriteLine($"Open this link, log in to {provider}, then paste the address your browser ends up on:");
            env.Out.WriteLine(login.LoginUrl.ToString());
            OpenBrowser(login, options, env);
            env.Out.Write("Redirected URL: ");
            callback = await (env.In ?? Console.In).ReadLineAsync(ct).ConfigureAwait(false);
        }
        else
        {
            try
            {
                kit.Listener.Start();
            }
            catch (IOException ex)
            {
                env.Error.WriteLine(ex.Message);
                env.Error.WriteLine("Run 'orbbot login --paste' to log in without the local listener.");
                return ExitCodes.Failure;
            }

            env.Out.WriteLine($"Log in to {provider} with this link (your browser should open; the redirect is caught on this PC):");
            env.Out.WriteLine(login.LoginUrl.ToString());
            OpenBrowser(login, options, env);
            callback = await WaitForCallbackAsync(kit, waitMinutes, env, ct).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(callback))
        {
            env.Error.WriteLine("No login was received. Run the command again to get a fresh link.");
            return ExitCodes.Failure;
        }

        SessionStatus result = await kit.Session.CompleteLoginAsync(callback, ct).ConfigureAwait(false);
        if (result is SessionReady)
        {
            env.Out.WriteLine($"{provider} login done. Today's token is stored, encrypted.");
            return ExitCodes.Success;
        }

        env.Error.WriteLine(result is SessionError failed ? $"{provider} login failed: {failed.Message}" : $"{provider} login did not complete.");
        return ExitCodes.Failure;
    }

    private static void OpenBrowser(SessionNeedsLogin login, CliOptions options, CliEnvironment env)
    {
        if (!options.Has("no-browser") && !BrowserLauncher.TryOpen(login.LoginUrl))
        {
            env.Out.WriteLine("(Could not open a browser; open the link yourself.)");
        }
    }

    private static async Task<string?> WaitForCallbackAsync(LoginKit kit, int waitMinutes, CliEnvironment env, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(waitMinutes), env.Clock);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        await foreach (string callback in kit.Listener.ListenAsync(both.Token).ConfigureAwait(false))
        {
            return callback;
        }

        return null;
    }
}
