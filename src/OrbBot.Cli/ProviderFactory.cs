using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using OrbBot.Adapters.Csv;
using OrbBot.Adapters.Fyers;
using OrbBot.Core.Ports;
using OrbBot.Core.Throttling;

namespace OrbBot.Cli;

/// <summary>
/// Picks a candle source by name. This is the one place that knows which adapters exist, so adding a broker means
/// adding a case here and nothing in Core or Application changes (spec section 4.6).
/// </summary>
internal static class ProviderFactory
{
    /// <summary>Creates a source, or prints why it cannot.</summary>
    public static ICandleSource? CreateCandleSource(string provider, string? csvDirectory, IConfiguration configuration, CliEnvironment env, ILoggerFactory logging)
    {
        switch (provider.ToUpperInvariant())
        {
            case "CSV":
                if (csvDirectory is null)
                {
                    env.Error.WriteLine("--provider csv needs a folder of CSV files (--data or --source).");
                    return null;
                }

                return new CsvCandleStore(csvDirectory);

            case "FYERS":
                FyersOptions fyers = FyersConfiguration.Read(configuration);
                IReadOnlyList<string> problems = fyers.Validate();
                if (problems.Count > 0)
                {
                    foreach (string problem in problems)
                    {
                        env.Error.WriteLine($"Config error: {problem}");
                    }

                    return null;
                }

                HttpClient http = env.HttpHandler is null ? new HttpClient() : new HttpClient(env.HttpHandler, disposeHandler: false);
                return new FyersHistoryClient(http, fyers, new CallThrottle(fyers.RateLimits(), env.Clock), env.Clock, logging.CreateLogger<FyersHistoryClient>());

            default:
                env.Error.WriteLine($"Unknown provider '{provider}'. Available: fyers, csv.");
                return null;
        }
    }
}
