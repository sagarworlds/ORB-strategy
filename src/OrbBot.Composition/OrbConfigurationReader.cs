using System.Globalization;
using Microsoft.Extensions.Configuration;
using OrbBot.Adapters.Fyers;
using OrbBot.Adapters.Paper;
using OrbBot.Application.Execution;
using OrbBot.Application.Live;
using OrbBot.Core.Settings;
using OrbBot.Infrastructure;
using OrbBot.Infrastructure.Configuration;
using OrbBot.Notifications.Telegram;

namespace OrbBot.Composition;

/// <summary>
/// Reads and validates the whole configuration at startup (spec section 9: fail fast with clear messages). Every problem is
/// reported in one pass, naming the key and what to do.
/// </summary>
public static class OrbConfigurationReader
{
    private static readonly string[] KnownChannels = ["Telegram", "Console"];

    /// <summary>Reads the configuration.</summary>
    /// <param name="configuration">The application configuration.</param>
    /// <param name="environment">Reads a process environment variable; null reads the real environment.</param>
    /// <returns>The configuration, or every problem found.</returns>
    public static LoadResult<OrbConfiguration> Read(IConfiguration configuration, Func<string, string?>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var errors = new List<string>();

        LoadResult<OrbSettings> settings = OrbSettingsLoader.Load(configuration);
        errors.AddRange(settings.Errors);

        ExecutionMode mode = ReadMode(configuration, errors);
        if (mode == ExecutionMode.Live)
        {
            environment ??= Environment.GetEnvironmentVariable;
            errors.AddRange(LiveOrderGate.Check(environment(LiveOrderGate.EnableVariable), configuration["Execution:StaticIp"]));
        }

        ProviderSelection providers = ReadProviders(configuration, mode, errors);
        string[] channels = ReadChannels(configuration, errors);

        int lots = int.TryParse(configuration["Execution:Lots"], NumberStyles.None, CultureInfo.InvariantCulture, out int parsedLots) ? parsedLots : 1;
        LiveOptions live = ReadLiveOptions(configuration, providers, mode, lots, errors);
        ExecutionOptions orders = ReadOrders(configuration, errors);
        if (mode == ExecutionMode.Live && orders.ProtectiveStop && (orders.ProtectiveStopBufferPercent is null || orders.ProtectiveStopLimitPercent is null))
        {
            errors.Add("Execution:ProtectiveStopBufferPercent and ProtectiveStopLimitPercent must be set for Live orders; they are your choice, so there is no default. Or set Execution:ProtectiveStop to false to trade without a broker-side stop.");
        }
        PaperOptions paper = ReadPaper(configuration, errors);

        FyersOptions fyers = FyersOptionsReader.Read(configuration);
        if (new[] { providers.MarketData, providers.Catalog, providers.Session }.Contains("Fyers", StringComparer.OrdinalIgnoreCase))
        {
            errors.AddRange(fyers.ValidateForLive());
        }

        TelegramOptions telegram = TelegramOptionsReader.Read(configuration);
        if (channels.Contains("Telegram", StringComparer.OrdinalIgnoreCase))
        {
            errors.AddRange(telegram.Validate());
        }

        if (errors.Count > 0 || settings.Value is null)
        {
            return LoadResult.Failure<OrbConfiguration>(errors);
        }

        return LoadResult.Success(new OrbConfiguration(
            settings.Value,
            live,
            fyers,
            telegram,
            orders,
            paper,
            providers,
            channels,
            configuration["Journal:Path"] ?? Path.Combine("data", "journal.db"),
            configuration["Calendar:Path"] ?? Path.Combine("config", "holidays.json"),
            configuration["Safety:StopFile"] ?? "STOP",
            configuration["Security:KeyDirectory"] ?? "keys",
            configuration["Security:TokenDirectory"] ?? Path.Combine("data", "tokens"),
            !bool.TryParse(configuration["Login:OpenBrowser"], out bool open) || open));
    }

    private static ProviderSelection ReadProviders(IConfiguration configuration, ExecutionMode mode, List<string> errors)
    {
        var providers = new ProviderSelection(
            configuration["Providers:MarketData"] ?? "Fyers",
            configuration["Providers:Catalog"] ?? "Fyers",
            configuration["Providers:Session"] ?? "Fyers",
            configuration["Providers:Execution"] ?? (mode == ExecutionMode.Paper ? "Paper" : "None"));

        Check("Providers:MarketData", providers.MarketData, ["Fyers"]);
        Check("Providers:Catalog", providers.Catalog, ["Fyers", "None"]);
        Check("Providers:Session", providers.Session, ["Fyers"]);
        Check("Providers:Execution", providers.Execution, ["None", "Paper"]);

        // No broker adapter can place real orders yet, so Live is refused here whatever else is set.
        if (mode == ExecutionMode.Live)
        {
            errors.Add("Execution:Mode is Live but no live order adapter is available in this version; use Paper or AlertsOnly.");
        }

        // The mode and the adapter must say the same thing, so a typo cannot quietly turn orders on or off.
        string expected = mode == ExecutionMode.Paper ? "Paper" : "None";
        if (mode != ExecutionMode.Live && !string.Equals(providers.Execution, expected, StringComparison.OrdinalIgnoreCase) && !errors.Any(e => e.StartsWith("Providers:Execution", StringComparison.Ordinal)))
        {
            errors.Add($"Providers:Execution is '{providers.Execution}' but Execution:Mode is '{mode}'; set Providers:Execution to {expected}.");
        }

        return providers;

        void Check(string key, string value, string[] allowed)
        {
            if (!allowed.Contains(value, StringComparer.OrdinalIgnoreCase))
            {
                errors.Add($"{key} '{value}' is not an available adapter; use one of: {string.Join(", ", allowed)}.");
            }
        }
    }

    private static string[] ReadChannels(IConfiguration configuration, List<string> errors)
    {
        string[] channels = configuration.GetSection("Notifications:Channels").GetChildren().Select(c => c.Value ?? string.Empty).ToArray();
        if (channels.Length == 0)
        {
            channels = ["Console"];
        }

        foreach (string channel in channels.Where(c => !KnownChannels.Contains(c, StringComparer.OrdinalIgnoreCase)))
        {
            errors.Add($"Notifications:Channels has '{channel}', which is not a channel; use Telegram or Console.");
        }

        return channels;
    }

    private static ExecutionMode ReadMode(IConfiguration configuration, List<string> errors)
    {
        string raw = configuration["Execution:Mode"] ?? "AlertsOnly";
        if (string.Equals(raw, "AlertsOnly", StringComparison.OrdinalIgnoreCase))
        {
            return ExecutionMode.AlertsOnly;
        }

        if (string.Equals(raw, "Paper", StringComparison.OrdinalIgnoreCase))
        {
            return ExecutionMode.Paper;
        }

        if (string.Equals(raw, "Live", StringComparison.OrdinalIgnoreCase))
        {
            return ExecutionMode.Live;
        }

        errors.Add($"Execution:Mode '{raw}' is not a mode; use AlertsOnly, Paper or Live.");
        return ExecutionMode.AlertsOnly;
    }

    private static ExecutionOptions ReadOrders(IConfiguration configuration, List<string> errors)
    {
        var defaults = new ExecutionOptions();
        IConfigurationSection section = configuration.GetSection("Execution");

        decimal Number(string key, decimal fallback)
        {
            string? raw = section[key];
            if (raw is null)
            {
                return fallback;
            }

            if (decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal value))
            {
                return value;
            }

            errors.Add($"Execution:{key} '{raw}' is not a number.");
            return fallback;
        }

        var lotSizes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (IConfigurationSection lot in section.GetSection("LotSizes").GetChildren())
        {
            if (int.TryParse(lot.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int units))
            {
                lotSizes[lot.Key] = units;
            }
            else
            {
                errors.Add($"Execution:LotSizes:{lot.Key} '{lot.Value}' is not a whole number of units.");
            }
        }

        decimal? Optional(string key) => string.IsNullOrWhiteSpace(section[key]) ? null : Number(key, 0m);

        bool protectiveStop = true;
        if (section["ProtectiveStop"] is { } rawStop && !bool.TryParse(rawStop, out protectiveStop))
        {
            errors.Add($"Execution:ProtectiveStop '{rawStop}' is not true or false.");
        }

        var options = new ExecutionOptions
        {
            ProtectiveStop = protectiveStop,
            ProtectiveStopBufferPercent = Optional("ProtectiveStopBufferPercent"),
            ProtectiveStopLimitPercent = Optional("ProtectiveStopLimitPercent"),
            MaxLossPerTradeRupees = Number("MaxLossPerTradeRupees", defaults.MaxLossPerTradeRupees),
            MaxDailyLossRupees = Number("MaxDailyLossRupees", defaults.MaxDailyLossRupees),
            EntryLimitBufferPercent = Number("EntryLimitBufferPercent", defaults.EntryLimitBufferPercent),
            EntryFillTimeout = TimeSpan.FromSeconds((double)Number("EntryFillTimeoutSeconds", (decimal)defaults.EntryFillTimeout.TotalSeconds)),
            MaxEntryDelay = TimeSpan.FromSeconds((double)Number("MaxEntryDelaySeconds", (decimal)defaults.MaxEntryDelay.TotalSeconds)),
            CostPerTradeRupees = Number("CostPerTradeRupees", defaults.CostPerTradeRupees),
            OptionTickSize = Number("OptionTickSize", defaults.OptionTickSize),
            LotSizes = lotSizes,
        };

        errors.AddRange(options.Validate());
        return options;
    }

    private static PaperOptions ReadPaper(IConfiguration configuration, List<string> errors)
    {
        var options = new PaperOptions();
        string? raw = configuration["Paper:SlippagePercent"];
        if (raw is not null)
        {
            if (decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal slippage))
            {
                options.SlippagePercent = slippage;
            }
            else
            {
                errors.Add($"Paper:SlippagePercent '{raw}' is not a number.");
            }
        }

        errors.AddRange(options.Validate());
        return options;
    }

    private static LiveOptions ReadLiveOptions(IConfiguration configuration, ProviderSelection providers, ExecutionMode mode, int lots, List<string> errors)
    {
        IConfigurationSection timing = configuration.GetSection("Timing");
        TimeSpan Seconds(string key, TimeSpan fallback)
        {
            string? raw = timing[key];
            if (raw is null)
            {
                return fallback;
            }

            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            {
                return TimeSpan.FromSeconds(value);
            }

            errors.Add($"Timing:{key} '{raw}' is not a number of seconds.");
            return fallback;
        }

        var defaults = new LiveOptions();
        int threshold = int.TryParse(timing["ApiFailureAlertThreshold"], NumberStyles.None, CultureInfo.InvariantCulture, out int t) ? t : defaults.ApiFailureAlertThreshold;
        if (timing["ApiFailureAlertThreshold"] is { } rawThreshold && !int.TryParse(rawThreshold, NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            errors.Add($"Timing:ApiFailureAlertThreshold '{rawThreshold}' is not a whole number.");
        }

        TimeOnly summary = defaults.SummaryTime;
        if (timing["SummaryTime"] is { } rawSummary && !TimeOnly.TryParseExact(rawSummary, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out summary))
        {
            errors.Add($"Timing:SummaryTime '{rawSummary}' is not a time such as 15:20.");
        }

        var live = new LiveOptions
        {
            CandleCloseBuffer = Seconds("CandleCloseBufferSeconds", defaults.CandleCloseBuffer),
            CandleRetryWindow = Seconds("CandleRetrySeconds", defaults.CandleRetryWindow),
            CandleRetryInterval = Seconds("CandleRetryIntervalSeconds", defaults.CandleRetryInterval),
            PricePollInterval = Seconds("PricePollSeconds", defaults.PricePollInterval),
            StaleFeedAfter = Seconds("StaleFeedSeconds", defaults.StaleFeedAfter),
            LoginPollInterval = Seconds("LoginPollSeconds", defaults.LoginPollInterval),
            ApiFailureAlertThreshold = threshold,
            SummaryTime = summary,
            Lots = lots,
            DataProviderName = providers.MarketData,
            OrdersLabel = TradingMode.For(mode)?.Title.ToLowerInvariant() ?? "off",
            Mode = mode,
            // Closing a position on the kill switch only means something when there is a position; alerts-only has none.
            ExitOnKillSwitch = mode != ExecutionMode.AlertsOnly && (!bool.TryParse(configuration["Execution:ExitOnKillSwitch"], out bool exitOnKill) || exitOnKill),
        };

        errors.AddRange(live.Validate().Select(e => "Timing: " + e));
        return live;
    }
}
