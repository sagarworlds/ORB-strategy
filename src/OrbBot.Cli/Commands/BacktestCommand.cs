using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using OrbBot.Application.Backtesting;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;
using OrbBot.Core.Time;
using OrbBot.Infrastructure;
using OrbBot.Infrastructure.Calendar;
using OrbBot.Infrastructure.Reporting;

namespace OrbBot.Cli.Commands;

/// <summary>
/// <c>orbbot backtest</c>: runs the owner's rules over stored candles with the same engines the live bot uses and writes
/// a report. The same data and settings always give the same report.
/// </summary>
internal static class BacktestCommand
{
    public const string Usage = """
        orbbot backtest --from 2026-01-01 --to 2026-12-31 [options]
          --data data            folder of CSV candle files; default data
          --provider csv         candle source (csv, fyers); default csv
          --underlying NIFTY     only these underlyings, comma separated; default all enabled
          --calendar FILE        holiday calendar; default Calendar:Path or config/holidays.json
          --reports reports      where reports/<run-id>/ is written; default reports
          --lots N               lots per simulated trade; default Execution:Lots or 1
          --lot-size N           add a rough rupee estimate using this lot size
          --cost-per-trade RS    per-trade costs for the estimate; default 0
          --config FILE          settings file; default config/appsettings.json
          --log-dir DIR          where log files go; default logs
        """;

    public static async Task<int> RunAsync(IReadOnlyList<string> args, CliEnvironment env, CancellationToken ct)
    {
        CliOptions options = CliOptions.Parse(args, ["from", "to", "data", "provider", "underlying", "calendar", "reports", "lots", "lot-size", "cost-per-trade", "config", "log-dir"], []);
        var errors = new List<string>(options.Errors);
        DateOnly? from = options.GetDate("from", errors);
        DateOnly? to = options.GetDate("to", errors);
        if (from is not null && to is not null && to < from)
        {
            errors.Add("--to is before --from.");
        }

        IConfiguration configuration = CliContext.LoadConfiguration(options.Get("config"));
        OrbSettings? settings = CliContext.LoadSettings(configuration, env.Error);
        int lots = ReadInt(options.Get("lots") ?? configuration["Execution:Lots"], "lots", 1, errors);
        RupeeModel? rupee = ReadRupeeModel(options, errors);

        if (settings is not null)
        {
            settings = FilterUnderlyings(settings, options.Get("underlying"), errors);
        }

        if (settings is not null && errors.Count == 0)
        {
            errors.AddRange(OrbSettingsValidator.Validate(settings, lots).Errors);
        }

        if (errors.Count > 0 || settings is null || from is null || to is null)
        {
            foreach (string error in errors)
            {
                env.Error.WriteLine(error);
            }

            env.Error.WriteLine(Usage);
            return ExitCodes.Usage;
        }

        string calendarPath = options.Get("calendar") ?? configuration["Calendar:Path"] ?? Path.Combine("config", "holidays.json");
        LoadResult<HolidayCalendar> calendar = HolidayCalendar.LoadFile(calendarPath);
        if (!calendar.IsSuccess)
        {
            foreach (string error in calendar.Errors)
            {
                env.Error.WriteLine($"Calendar error: {error}");
            }

            return ExitCodes.Usage;
        }

        WarnAboutCalendarCoverage(calendar.Value!, settings, from.Value, to.Value, env.Error);

        using ILoggerFactory logging = CliContext.CreateLogging(options.Get("log-dir"));
        ICandleSource? source = ProviderFactory.CreateCandleSource(options.Get("provider") ?? "csv", options.Get("data") ?? "data", configuration, env, logging);
        if (source is null)
        {
            return ExitCodes.Usage;
        }

        try
        {
            var runner = new BacktestRunner(source, calendar.Value!, settings, logging.CreateLogger<BacktestRunner>());
            BacktestResult result = await runner.RunAsync(new BacktestRequest(from.Value, to.Value, lots), ct).ConfigureAwait(false);
            BacktestReportFiles report = BacktestReportBuilder.Build(result, rupee);
            string directory = BacktestReportWriter.Write(options.Get("reports") ?? "reports", report);

            env.Out.Write(report.ConsoleText);
            env.Out.WriteLine($"Report files: {directory}");
            return ExitCodes.Success;
        }
        catch (MarketDataException ex)
        {
            env.Error.WriteLine($"Backtest stopped: {ex.Message}");
            return ExitCodes.Failure;
        }
        catch (ReportWriteException ex)
        {
            env.Error.WriteLine(ex.Message);
            return ExitCodes.Failure;
        }
    }

    private static OrbSettings? FilterUnderlyings(OrbSettings settings, string? filter, List<string> errors)
    {
        if (filter is null)
        {
            return settings;
        }

        string[] wanted = filter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        UnderlyingSetting[] kept = settings.Underlyings
            .Select(u => u with { Enabled = u.Enabled && wanted.Contains(u.Underlying.Code, StringComparer.OrdinalIgnoreCase) })
            .ToArray();

        if (!kept.Any(u => u.Enabled))
        {
            errors.Add($"--underlying '{filter}' matches no enabled underlying.");
            return null;
        }

        // With one index left there is nothing to tie-break, but the validator still wants the tie-break enabled.
        string tieBreak = kept.Any(u => u.Enabled && string.Equals(u.Underlying.Code, settings.TieBreak, StringComparison.OrdinalIgnoreCase))
            ? settings.TieBreak
            : kept.First(u => u.Enabled).Underlying.Code;
        return settings with { Underlyings = kept, TieBreak = tieBreak };
    }

    private static RupeeModel? ReadRupeeModel(CliOptions options, List<string> errors)
    {
        if (options.Get("lot-size") is null)
        {
            return null;
        }

        int lotSize = ReadInt(options.Get("lot-size"), "lot-size", 0, errors);
        decimal cost = 0;
        if (options.Get("cost-per-trade") is { } text && !decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out cost))
        {
            errors.Add($"--cost-per-trade '{text}' is not a number.");
        }

        if (lotSize < 1)
        {
            errors.Add("--lot-size must be at least 1.");
        }

        return new RupeeModel(lotSize, cost);
    }

    private static int ReadInt(string? text, string name, int fallback, List<string> errors)
    {
        if (text is null)
        {
            return fallback;
        }

        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value))
        {
            return value;
        }

        errors.Add($"--{name} '{text}' is not a whole number.");
        return fallback;
    }

    private static void WarnAboutCalendarCoverage(HolidayCalendar calendar, OrbSettings settings, DateOnly from, DateOnly to, TextWriter error)
    {
        foreach (Exchange exchange in settings.Underlyings.Where(u => u.Enabled).Select(u => u.Underlying.Exchange).Distinct())
        {
            for (int year = from.Year; year <= to.Year; year++)
            {
                if (!calendar.CoversYear(exchange, year))
                {
                    error.WriteLine($"Warning: the holiday calendar has no {year} entry for {exchange}; its holidays will show up as data-gap days.");
                }
            }
        }
    }
}
