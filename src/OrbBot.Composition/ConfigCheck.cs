using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using OrbBot.Application.Execution;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;
using OrbBot.Core.Time;
using OrbBot.Infrastructure;
using OrbBot.Infrastructure.Calendar;
using OrbBot.Infrastructure.Security;

namespace OrbBot.Composition;

/// <summary>How serious a finding is.</summary>
public enum FindingSeverity
{
    /// <summary>Checked and fine.</summary>
    Ok,

    /// <summary>The bot will run, but the owner should know.</summary>
    Warning,

    /// <summary>The bot cannot run until this is fixed.</summary>
    Error,
}

/// <summary>One line of the check.</summary>
/// <param name="Severity">How serious it is.</param>
/// <param name="Text">What was found, and what to do.</param>
public sealed record Finding(FindingSeverity Severity, string Text);

/// <summary>The result of <c>orbbot check-config</c>.</summary>
/// <param name="Findings">Every finding, in the order checked.</param>
public sealed record ConfigReport(IReadOnlyList<Finding> Findings)
{
    /// <summary>Gets whether anything blocks the bot from running.</summary>
    public bool HasErrors => Findings.Any(f => f.Severity == FindingSeverity.Error);
}

/// <summary>Checks everything the bot needs before the morning, without placing a call to any broker.</summary>
public static class ConfigCheck
{
    /// <summary>Runs the checks.</summary>
    /// <param name="configuration">The application configuration.</param>
    /// <param name="clock">The clock, to judge which calendar years are needed.</param>
    /// <param name="logs">Logger factory.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>All findings.</returns>
    public static async Task<ConfigReport> RunAsync(IConfiguration configuration, TimeProvider clock, ILoggerFactory logs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logs);
        var findings = new List<Finding>();

        LoadResult<OrbConfiguration> read = OrbConfigurationReader.Read(configuration);
        if (!read.IsSuccess)
        {
            findings.AddRange(read.Errors.Select(e => new Finding(FindingSeverity.Error, e)));
            return new ConfigReport(findings);
        }

        OrbConfiguration config = read.Value!;
        findings.Add(new Finding(FindingSeverity.Ok, $"Strategy settings are valid; watching {string.Join(", ", config.Settings.Underlyings.Where(u => u.Enabled).Select(u => u.Underlying.Code))}."));
        findings.Add(new Finding(FindingSeverity.Ok, $"Providers: data {config.Providers.MarketData}, catalog {config.Providers.Catalog}, session {config.Providers.Session}, orders {config.Providers.Execution}. Mode: {Describe(config.Live.Mode)}."));
        CheckOrders(config, findings);

        CheckChannels(config, findings);
        CheckCalendar(config, clock, findings);
        CheckFolders(config, findings);
        await CheckLoginAsync(config, clock, logs, findings, ct).ConfigureAwait(false);

        if (File.Exists(config.StopFilePath))
        {
            findings.Add(new Finding(FindingSeverity.Warning, $"A STOP file exists at '{config.StopFilePath}', so no entries will be taken until you delete it."));
        }

        return new ConfigReport(findings);
    }

    private static string Describe(ExecutionMode mode) => mode switch
    {
        ExecutionMode.Paper => "paper trading (simulated orders; no real order is ever sent)",
        ExecutionMode.Live => "LIVE (real orders with real money)",
        _ => "alerts only",
    };

    private static void CheckOrders(OrbConfiguration config, List<Finding> findings)
    {
        if (TradingMode.For(config.Live.Mode) is not { } trading)
        {
            return;
        }

        string kind = trading.Title.ToLowerInvariant();

        if (config.Orders.MaxLossPerTradeRupees == 0 && config.Orders.MaxDailyLossRupees == 0)
        {
            findings.Add(new Finding(FindingSeverity.Warning, $"No loss limit is set (Execution:MaxLossPerTradeRupees and MaxDailyLossRupees are 0), so every {kind} trade uses the full Execution:Lots. Set one before trusting the run with your sizing."));
        }

        string[] watched = config.Settings.Underlyings.Where(u => u.Enabled).Select(u => u.Underlying.Code).ToArray();
        string[] fromConfig = watched.Where(c => config.Orders.LotSizes.ContainsKey(c)).ToArray();
        if (fromConfig.Length > 0)
        {
            findings.Add(new Finding(FindingSeverity.Warning, $"Lot sizes for {string.Join(", ", fromConfig)} come from Execution:LotSizes and are used only when the catalog cannot give one. Exchanges change lot sizes, so check them against the exchange circular."));
        }

        if (string.Equals(config.Providers.Catalog, "None", StringComparison.OrdinalIgnoreCase))
        {
            string[] missing = watched.Where(c => !config.Orders.LotSizes.ContainsKey(c)).ToArray();
            if (missing.Length > 0)
            {
                findings.Add(new Finding(FindingSeverity.Warning, $"No catalog is configured and Execution:LotSizes has no entry for {string.Join(", ", missing)}, so no {kind} order can be placed for them."));
            }
        }

        if (trading == TradingMode.Paper)
        {
            findings.Add(new Finding(FindingSeverity.Ok, $"Paper fills assume {config.Paper.SlippagePercent}% slippage and cost Rs {config.Orders.CostPerTradeRupees} a trade."));
        }
    }

    private static void CheckChannels(OrbConfiguration config, List<Finding> findings)
    {
        bool telegram = config.Channels.Contains("Telegram", StringComparer.OrdinalIgnoreCase);
        findings.Add(telegram
            ? new Finding(FindingSeverity.Ok, "Telegram is configured: messages go to your chat and commands are accepted from it only.")
            : new Finding(FindingSeverity.Warning, "Telegram is not in Notifications:Channels, so you will see messages on this PC's console only and cannot use /stop or /login from your phone."));
    }

    private static void CheckCalendar(OrbConfiguration config, TimeProvider clock, List<Finding> findings)
    {
        LoadResult<HolidayCalendar> calendar = HolidayCalendar.LoadFile(config.CalendarPath);
        if (!calendar.IsSuccess)
        {
            findings.AddRange(calendar.Errors.Select(e => new Finding(FindingSeverity.Error, e)));
            return;
        }

        IEnumerable<Exchange> watched = config.Settings.Underlyings.Where(u => u.Enabled).Select(u => u.Underlying.Exchange).Distinct();
        IReadOnlyList<string> gaps = calendar.Value!.CoverageWarnings(Ist.DateOf(clock.GetUtcNow()), watched);
        findings.AddRange(gaps.Select(g => new Finding(FindingSeverity.Warning, g)));
        if (gaps.Count == 0)
        {
            findings.Add(new Finding(FindingSeverity.Ok, "The holiday calendar covers this year and next for every watched exchange."));
        }
    }

    private static void CheckFolders(OrbConfiguration config, List<Finding> findings)
    {
        foreach ((string what, string? directory) in new[]
        {
            ("journal", Path.GetDirectoryName(Path.GetFullPath(config.JournalPath))),
            ("encrypted token", Path.GetFullPath(config.TokenDirectory)),
            ("key ring", Path.GetFullPath(config.KeyDirectory)),
        })
        {
            try
            {
                Directory.CreateDirectory(directory!);
                findings.Add(new Finding(FindingSeverity.Ok, $"The {what} folder '{directory}' is writable."));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                findings.Add(new Finding(FindingSeverity.Error, $"Cannot create the {what} folder '{directory}': {ex.Message}"));
            }
        }
    }

    private static async Task CheckLoginAsync(OrbConfiguration config, TimeProvider clock, ILoggerFactory logs, List<Finding> findings, CancellationToken ct)
    {
        var tokens = new DataProtectionTokenStore(config.KeyDirectory, config.TokenDirectory, logs.CreateLogger<DataProtectionTokenStore>());
        StoredToken? token = await tokens.GetAsync("Fyers", ct).ConfigureAwait(false);
        findings.Add(token is not null && token.IssuedOn == Ist.DateOf(clock.GetUtcNow())
            ? new Finding(FindingSeverity.Ok, "A Fyers login for today is stored.")
            : new Finding(FindingSeverity.Ok, "No Fyers login for today yet; the bot will send you the login link when it starts (or run 'orbbot login' first)."));
    }
}
