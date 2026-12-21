using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using OrbBot.Composition;

namespace OrbBot.Cli.Commands;

/// <summary>
/// <c>orbbot check-config</c>: checks everything the bot needs before the morning, in one pass, without calling a broker.
/// Run it after changing a setting and after updating the holiday calendar.
/// </summary>
internal static class CheckConfigCommand
{
    public const string Usage = """
        orbbot check-config [options]
          --config FILE    settings file; default config/appsettings.json
          --log-dir DIR    where log files go; default logs
        Exit code 0 when the bot can run (warnings are fine), 2 when something must be fixed.
        """;

    public static async Task<int> RunAsync(IReadOnlyList<string> args, CliEnvironment env, CancellationToken ct)
    {
        CliOptions options = CliOptions.Parse(args, ["config", "log-dir"], []);
        if (options.Errors.Count > 0)
        {
            foreach (string error in options.Errors)
            {
                env.Error.WriteLine(error);
            }

            env.Error.WriteLine(Usage);
            return ExitCodes.Usage;
        }

        IConfiguration configuration = CliContext.LoadConfiguration(options.Get("config"));
        using ILoggerFactory logging = CliContext.CreateLogging(options.Get("log-dir"));
        ConfigReport report = await ConfigCheck.RunAsync(configuration, env.Clock, logging, ct).ConfigureAwait(false);

        foreach (Finding finding in report.Findings)
        {
            string label = finding.Severity switch
            {
                FindingSeverity.Ok => "  ok    ",
                FindingSeverity.Warning => "  WARN  ",
                _ => "  ERROR ",
            };
            env.Out.WriteLine(label + finding.Text);
        }

        env.Out.WriteLine(report.HasErrors ? "The bot cannot run until the errors above are fixed." : "The bot can run.");
        return report.HasErrors ? ExitCodes.Usage : ExitCodes.Success;
    }
}
