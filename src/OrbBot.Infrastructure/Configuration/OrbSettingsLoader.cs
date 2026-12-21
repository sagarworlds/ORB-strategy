using System.Globalization;
using Microsoft.Extensions.Configuration;
using OrbBot.Core.Domain;
using OrbBot.Core.Settings;

namespace OrbBot.Infrastructure.Configuration;

/// <summary>
/// Reads <see cref="OrbSettings"/> from the <c>Orb</c> configuration section and validates them, so a typo fails at
/// startup (<c>orbbot check-config</c>) with a message that names the key, never mid-session.
/// </summary>
public static class OrbSettingsLoader
{
    private const string Section = "Orb";

    /// <summary>Loads and validates the strategy settings.</summary>
    /// <param name="configuration">The application configuration.</param>
    /// <returns>The settings, or every problem found. Keys that are absent take the owner's defaults.</returns>
    public static LoadResult<OrbSettings> Load(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var reader = new Reader(configuration.GetSection(Section));
        var defaults = new OrbSettings();

        var settings = new OrbSettings
        {
            Underlyings = reader.Underlyings(defaults.Underlyings),
            TieBreak = reader.Text("TieBreak", defaults.TieBreak),
            RangeStart = reader.Time("RangeStart", defaults.RangeStart),
            RangeEnd = reader.Time("RangeEnd", defaults.RangeEnd),
            ConfirmFiveMinCloses = reader.Integer("ConfirmFiveMinCloses", defaults.ConfirmFiveMinCloses),
            AllowFifteenMinClose = reader.Boolean("AllowFifteenMinClose", defaults.AllowFifteenMinClose),
            EntryCutoff = reader.Time("EntryCutoff", defaults.EntryCutoff),
            TimeExit = reader.Time("TimeExit", defaults.TimeExit),
            SkipRiskPercent = reader.Number("SkipRiskPercent", defaults.SkipRiskPercent),
            AfterSkip = reader.Choice("AfterSkip", defaults.AfterSkip),
            TargetMultiples = reader.Numbers("TargetMultiples", defaults.TargetMultiples),
            ExitMode = reader.Choice("ExitMode", defaults.ExitMode),
            MaxTradesPerDay = reader.Integer("MaxTradesPerDay", defaults.MaxTradesPerDay),
            ItmDepth = reader.Integer("ItmDepth", defaults.ItmDepth),
            Expiry = reader.Choice("Expiry", defaults.Expiry),
            DefaultDelta = reader.Number("DefaultDelta", defaults.DefaultDelta),
        };

        var errors = new List<string>(reader.Errors);

        // Runners needs 2+ lots, and lots live in the execution settings, so read them here for the cross-check.
        var execution = new Reader(configuration.GetSection("Execution"), "Execution");
        int lots = execution.Integer("Lots", 1);
        errors.AddRange(execution.Errors);

        if (errors.Count == 0)
        {
            errors.AddRange(OrbSettingsValidator.Validate(settings, lots).Errors);
        }

        return errors.Count == 0 ? LoadResult.Success<OrbSettings>(settings) : LoadResult.Failure<OrbSettings>(errors);
    }

    /// <summary>Typed reads from one configuration section that collect errors instead of throwing.</summary>
    private sealed class Reader(IConfigurationSection section, string? name = null)
    {
        private readonly string _name = name ?? Section;
        private readonly List<string> _errors = [];

        public IReadOnlyList<string> Errors => _errors;

        public string Text(string key, string fallback) => section[key] ?? fallback;

        public int Integer(string key, int fallback) =>
            Parse(key, fallback, "a whole number", (string raw, out int value) => int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value));

        public decimal Number(string key, decimal fallback) =>
            Parse(key, fallback, "a number", (string raw, out decimal value) => decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out value));

        public bool Boolean(string key, bool fallback) =>
            Parse(key, fallback, "true or false", (string raw, out bool value) => bool.TryParse(raw, out value));

        public TimeOnly Time(string key, TimeOnly fallback) =>
            Parse(key, fallback, "a time such as 09:30", (string raw, out TimeOnly value) => TimeOnly.TryParseExact(raw, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out value));

        public TEnum Choice<TEnum>(string key, TEnum fallback)
            where TEnum : struct, Enum =>
            Parse(key, fallback, $"one of {string.Join(", ", Enum.GetNames<TEnum>())}", (string raw, out TEnum value) =>
                Enum.TryParse(raw, ignoreCase: true, out value) && Enum.IsDefined(value));

        public IReadOnlyList<decimal> Numbers(string key, IReadOnlyList<decimal> fallback)
        {
            IConfigurationSection list = section.GetSection(key);
            IConfigurationSection[] items = list.GetChildren().ToArray();
            if (items.Length == 0)
            {
                return fallback;
            }

            var values = new List<decimal>();
            foreach (IConfigurationSection item in items)
            {
                if (decimal.TryParse(item.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal value))
                {
                    values.Add(value);
                }
                else
                {
                    _errors.Add($"{_name}:{key}:{item.Key} '{item.Value}' is not a number.");
                }
            }

            return values;
        }

        public IReadOnlyList<UnderlyingSetting> Underlyings(IReadOnlyList<UnderlyingSetting> fallback)
        {
            IConfigurationSection[] items = section.GetSection("Underlyings").GetChildren().ToArray();
            if (items.Length == 0)
            {
                return fallback;
            }

            var settings = new List<UnderlyingSetting>();
            foreach (IConfigurationSection item in items)
            {
                string path = $"{_name}:Underlyings:{item.Key}";
                string? code = item["Code"];
                if (string.IsNullOrWhiteSpace(code))
                {
                    _errors.Add($"{path}:Code is required.");
                    continue;
                }

                if (!Enum.TryParse(item["Exchange"], ignoreCase: true, out Exchange exchange) || !Enum.IsDefined(exchange))
                {
                    _errors.Add($"{path}:Exchange '{item["Exchange"]}' must be one of {string.Join(", ", Enum.GetNames<Exchange>())}.");
                    continue;
                }

                // Equity indices are read on spot; MCX instruments are read on the front-month future (spec 3.9).
                InstrumentKind kind = exchange == Exchange.Mcx ? InstrumentKind.Future : InstrumentKind.Index;
                bool enabled = !bool.TryParse(item["Enabled"], out bool parsed) || parsed;
                settings.Add(new UnderlyingSetting(new Underlying(code.Trim().ToUpperInvariant(), exchange, kind), enabled));
            }

            return settings;
        }

        private delegate bool TryParser<T>(string raw, out T value);

        private T Parse<T>(string key, T fallback, string expected, TryParser<T> tryParse)
        {
            string? raw = section[key];
            if (raw is null)
            {
                return fallback;
            }

            if (tryParse(raw, out T value))
            {
                return value;
            }

            _errors.Add($"{_name}:{key} '{raw}' is not valid; expected {expected}.");
            return fallback;
        }
    }
}
