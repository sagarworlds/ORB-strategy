using System.Globalization;
using Microsoft.Extensions.Configuration;
using OrbBot.Adapters.Fyers;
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
    /// <returns>The configuration, or every problem found.</returns>
    public static LoadResult<OrbConfiguration> Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var errors = new List<string>();

        LoadResult<OrbSettings> settings = OrbSettingsLoader.Load(configuration);
        errors.AddRange(settings.Errors);

        ProviderSelection providers = ReadProviders(configuration, errors);
        string[] channels = ReadChannels(configuration, errors);
        CheckExecutionMode(configuration, errors);

        int lots = int.TryParse(configuration["Execution:Lots"], NumberStyles.None, CultureInfo.InvariantCulture, out int parsedLots) ? parsedLots : 1;
        LiveOptions live = ReadLiveOptions(configuration, providers, lots, errors);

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
            providers,
            channels,
            configuration["Journal:Path"] ?? Path.Combine("data", "journal.db"),
            configuration["Calendar:Path"] ?? Path.Combine("config", "holidays.json"),
            configuration["Safety:StopFile"] ?? "STOP",
            configuration["Security:KeyDirectory"] ?? "keys",
            configuration["Security:TokenDirectory"] ?? Path.Combine("data", "tokens"),
            !bool.TryParse(configuration["Login:OpenBrowser"], out bool open) || open));
    }

    private static ProviderSelection ReadProviders(IConfiguration configuration, List<string> errors)
    {
        var providers = new ProviderSelection(
            configuration["Providers:MarketData"] ?? "Fyers",
            configuration["Providers:Catalog"] ?? "Fyers",
            configuration["Providers:Session"] ?? "Fyers",
            configuration["Providers:Execution"] ?? "None");

        Check("Providers:MarketData", providers.MarketData, ["Fyers"]);
        Check("Providers:Catalog", providers.Catalog, ["Fyers", "None"]);
        Check("Providers:Session", providers.Session, ["Fyers"]);
        Check("Providers:Execution", providers.Execution, ["None"]);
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

    private static void CheckExecutionMode(IConfiguration configuration, List<string> errors)
    {
        string mode = configuration["Execution:Mode"] ?? "AlertsOnly";
        if (!string.Equals(mode, "AlertsOnly", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"Execution:Mode '{mode}' is not available yet: the bot only sends alerts until paper trading (Phase 4) and live orders (Phase 5) exist. Set it to AlertsOnly.");
        }
    }

    private static LiveOptions ReadLiveOptions(IConfiguration configuration, ProviderSelection providers, int lots, List<string> errors)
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
            OrdersLabel = "off",
        };

        errors.AddRange(live.Validate().Select(e => "Timing: " + e));
        return live;
    }
}
