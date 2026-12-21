using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using OrbBot.Adapters.Csv;
using OrbBot.Application.Downloading;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;

namespace OrbBot.Cli.Commands;

/// <summary>
/// <c>orbbot download</c>: copies candle history from a provider into monthly CSV files. It stays within the
/// provider's rate limits and resumes: months already stored in full are skipped.
/// </summary>
internal static class DownloadCommand
{
    public const string Usage = """
        orbbot download --underlying NIFTY --interval 5m --from 2026-01-01 --to 2026-12-31 [options]
          --provider fyers     where history comes from (fyers, csv); default fyers
          --interval 1m|5m|15m the candle length
          --out data           folder for the CSV files; default data
          --force              fetch months again even if already stored
          --source DIR         with --provider csv, the folder to copy from
          --config FILE        settings file; default config/appsettings.json
          --log-dir DIR        where log files go; default logs
        The Fyers app id and today's access token come from user secrets or the
        Fyers__AppId and Fyers__AccessToken environment variables, never from files in the repository.
        """;

    public static async Task<int> RunAsync(IReadOnlyList<string> args, CliEnvironment env, CancellationToken ct)
    {
        CliOptions options = CliOptions.Parse(args, ["provider", "underlying", "interval", "from", "to", "out", "source", "config", "log-dir"], ["force"]);
        var errors = new List<string>(options.Errors);
        DateOnly? from = options.GetDate("from", errors);
        DateOnly? to = options.GetDate("to", errors);
        string? code = options.Get("underlying");
        CandleInterval interval = default;
        if (code is null)
        {
            errors.Add("--underlying is required, for example NIFTY.");
        }

        if (options.Get("interval") is not { } intervalText || !CsvLayout.TryParseInterval(intervalText, out interval))
        {
            errors.Add("--interval must be 1m, 5m or 15m.");
        }

        if (from is not null && to is not null && to < from)
        {
            errors.Add("--to is before --from.");
        }

        IConfiguration configuration = CliContext.LoadConfiguration(options.Get("config"));
        OrbSettings? settings = CliContext.LoadSettings(configuration, env.Error);
        Underlying? underlying = settings?.Underlyings.Select(u => u.Underlying)
            .FirstOrDefault(u => string.Equals(u.Code, code, StringComparison.OrdinalIgnoreCase));
        if (code is not null && settings is not null && underlying is null)
        {
            errors.Add($"--underlying '{code}' is not in Orb:Underlyings.");
        }

        if (errors.Count > 0 || settings is null || underlying is null || from is null || to is null)
        {
            foreach (string error in errors)
            {
                env.Error.WriteLine(error);
            }

            env.Error.WriteLine(Usage);
            return ExitCodes.Usage;
        }

        using ILoggerFactory logging = CliContext.CreateLogging(options.Get("log-dir"));
        string provider = options.Get("provider") ?? "fyers";
        ICandleSource? source = ProviderFactory.CreateCandleSource(provider, options.Get("source"), configuration, env, logging);
        if (source is null)
        {
            return ExitCodes.Usage;
        }

        var archive = new CsvCandleStore(options.Get("out") ?? "data");
        var downloader = new CandleDownloader(source, archive, env.Clock, logging.CreateLogger<CandleDownloader>());
        var request = new DownloadRequest(InstrumentRef.Spot(underlying), interval, from.Value, to.Value, options.Has("force"));

        try
        {
            DownloadSummary summary = await downloader.DownloadAsync(request, ct).ConfigureAwait(false);
            foreach (DownloadMonthResult month in summary.Months)
            {
                env.Out.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{underlying.Code} {CsvLayout.IntervalCode(interval)} {month.Month}: {month.Outcome}{(month.Candles > 0 ? $" ({month.Candles} candles)" : string.Empty)}"));
            }

            return ExitCodes.Success;
        }
        catch (MarketDataException ex)
        {
            env.Error.WriteLine($"Download stopped: {ex.Message}");
            env.Error.WriteLine(ex.Failure == MarketDataFailure.LoginRequired
                ? "Log in to the broker, update the access token, and run the same command again: months already stored are skipped."
                : "Run the same command again to resume: months already stored are skipped.");
            return ExitCodes.Failure;
        }
    }
}
