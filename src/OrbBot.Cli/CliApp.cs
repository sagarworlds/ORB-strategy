using OrbBot.Cli.Commands;

namespace OrbBot.Cli;

/// <summary>The command-line entry point, kept separate from <c>Main</c> so tests can run whole commands in-process.</summary>
public static class CliApp
{
    private const string Help = """
        orbbot: ORB bot command line

        Commands:
          download      copy candle history from a broker into monthly CSV files
          backtest      run the owner's rules over stored candles and write a report
          login         log in to the broker for today (before the worker starts, or any time)
          check-config  check settings, calendar, folders and credentials without calling a broker

        Run a command with no options to see its usage.
        """;

    /// <summary>Runs one command.</summary>
    /// <param name="args">The command line: the command name, then its options.</param>
    /// <param name="environment">Output, clock and network seams.</param>
    /// <param name="ct">Cancellation, for example from Ctrl+C.</param>
    /// <returns>0 on success, 1 when the command could not finish, 2 for a wrong command line or configuration.</returns>
    public static async Task<int> RunAsync(IReadOnlyList<string> args, CliEnvironment environment, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(environment);

        if (args.Count == 0 || args[0] is "help" or "--help" or "-h")
        {
            environment.Out.WriteLine(Help);
            return args.Count == 0 ? ExitCodes.Usage : ExitCodes.Success;
        }

        string[] rest = args.Skip(1).ToArray();
        try
        {
            return args[0] switch
            {
                "download" => await DownloadCommand.RunAsync(rest, environment, ct).ConfigureAwait(false),
                "backtest" => await BacktestCommand.RunAsync(rest, environment, ct).ConfigureAwait(false),
                "login" => await LoginCommand.RunAsync(rest, environment, ct).ConfigureAwait(false),
                "check-config" => await CheckConfigCommand.RunAsync(rest, environment, ct).ConfigureAwait(false),
                _ => UnknownCommand(args[0], environment),
            };
        }
        catch (OperationCanceledException)
        {
            environment.Error.WriteLine("Cancelled.");
            return ExitCodes.Failure;
        }
    }

    private static int UnknownCommand(string name, CliEnvironment environment)
    {
        environment.Error.WriteLine($"Unknown command '{name}'.");
        environment.Error.WriteLine(Help);
        return ExitCodes.Usage;
    }
}
