using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using OrbBot.Core.Settings;
using OrbBot.Infrastructure;
using OrbBot.Infrastructure.Configuration;
using Serilog;
using Serilog.Extensions.Logging;

namespace OrbBot.Cli;

/// <summary>Shared start-up for commands: configuration, validated strategy settings and logging.</summary>
internal static class CliContext
{
    /// <summary>Builds configuration from the JSON file (if present), user secrets and environment variables.</summary>
    public static IConfiguration LoadConfiguration(string? path)
    {
        string file = path ?? Path.Combine("config", "appsettings.json");
        return new ConfigurationBuilder()
            .AddJsonFile(Path.GetFullPath(file), optional: true)
            .AddUserSecrets(typeof(CliContext).Assembly, optional: true)
            .AddEnvironmentVariables()
            .Build();
    }

    /// <summary>Loads and validates the strategy settings, printing every problem on failure.</summary>
    public static OrbSettings? LoadSettings(IConfiguration configuration, TextWriter error)
    {
        LoadResult<OrbSettings> result = OrbSettingsLoader.Load(configuration);
        if (result.IsSuccess)
        {
            return result.Value;
        }

        foreach (string message in result.Errors)
        {
            error.WriteLine($"Config error: {message}");
        }

        return null;
    }

    /// <summary>Creates a logger factory that writes structured logs to stderr and a rolling file. Secrets are never logged by the code that uses it.</summary>
    public static ILoggerFactory CreateLogging(string? logDirectory)
    {
        string directory = logDirectory ?? "logs";
        Serilog.Core.Logger logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Console(standardErrorFromLevel: Serilog.Events.LogEventLevel.Verbose)
            .WriteTo.File(Path.Combine(directory, "orbbot-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14)
            .CreateLogger();
        return new SerilogLoggerFactory(logger, dispose: true);
    }
}
