using System.Globalization;
using System.Text.Json;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;

namespace OrbBot.Infrastructure.Calendar;

/// <summary>
/// A trading calendar read from <c>config/holidays.json</c> (spec section 5.4). The owner updates the file each year
/// from the exchanges' official circulars. Weekends never trade; holidays and special sessions (for example Muhurat
/// trading) are days the bot does not run.
/// </summary>
/// <remarks>
/// Expected file shape: <c>{ "NSE": { "2026": { "holidays": ["2026-01-26"], "specialSessions": ["2026-11-08"] } } }</c>.
/// </remarks>
public sealed class HolidayCalendar : ITradingCalendar
{
    private readonly IReadOnlyDictionary<Exchange, IReadOnlyDictionary<int, HashSet<DateOnly>>> _closedDays;

    private HolidayCalendar(IReadOnlyDictionary<Exchange, IReadOnlyDictionary<int, HashSet<DateOnly>>> closedDays)
    {
        _closedDays = closedDays;
    }

    /// <summary>Reads a calendar file.</summary>
    /// <param name="path">Path to the JSON file.</param>
    /// <returns>The calendar, or every problem with the file (missing, unreadable, malformed).</returns>
    public static LoadResult<HolidayCalendar> LoadFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch (FileNotFoundException)
        {
            return LoadResult.Failure<HolidayCalendar>([$"Holiday calendar '{path}' does not exist. Create it from the exchanges' circulars (see config/holidays.example.json)."]);
        }
        catch (DirectoryNotFoundException)
        {
            return LoadResult.Failure<HolidayCalendar>([$"Holiday calendar '{path}' does not exist. Create it from the exchanges' circulars (see config/holidays.example.json)."]);
        }
        catch (IOException ex)
        {
            return LoadResult.Failure<HolidayCalendar>([$"Cannot read holiday calendar '{path}': {ex.Message}"]);
        }
        catch (UnauthorizedAccessException ex)
        {
            return LoadResult.Failure<HolidayCalendar>([$"Not allowed to read holiday calendar '{path}': {ex.Message}"]);
        }
    }

    /// <summary>Parses calendar JSON.</summary>
    /// <param name="json">The file contents.</param>
    /// <returns>The calendar, or every problem found so the owner can fix them in one pass.</returns>
    public static LoadResult<HolidayCalendar> Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var errors = new List<string>();
        var data = new Dictionary<Exchange, IReadOnlyDictionary<int, HashSet<DateOnly>>>();

        try
        {
            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return LoadResult.Failure<HolidayCalendar>(["Holiday calendar must be a JSON object keyed by exchange."]);
            }

            foreach (JsonProperty exchangeEntry in document.RootElement.EnumerateObject())
            {
                // Keys starting with an underscore are notes for the owner, such as "_comment".
                if (exchangeEntry.Name.StartsWith('_'))
                {
                    continue;
                }

                if (!Enum.TryParse(exchangeEntry.Name, ignoreCase: true, out Exchange exchange) || !Enum.IsDefined(exchange))
                {
                    errors.Add($"Unknown exchange '{exchangeEntry.Name}'; use NSE, BSE or MCX.");
                    continue;
                }

                data[exchange] = ParseExchange(exchange, exchangeEntry.Value, errors);
            }
        }
        catch (JsonException ex)
        {
            return LoadResult.Failure<HolidayCalendar>([$"Holiday calendar is not valid JSON: {ex.Message}"]);
        }

        return errors.Count == 0 ? LoadResult.Success<HolidayCalendar>(new HolidayCalendar(data)) : LoadResult.Failure<HolidayCalendar>(errors);
    }

    /// <inheritdoc />
    /// <remarks>
    /// For a year the file does not cover, only weekends are excluded: the bot cannot know the holidays. Use
    /// <see cref="CoverageWarnings"/> so <c>check-config</c> tells the owner to add that year.
    /// </remarks>
    public bool IsTradingDay(Exchange exchange, DateOnly tradeDate)
    {
        if (tradeDate.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            return false;
        }

        return !(_closedDays.TryGetValue(exchange, out IReadOnlyDictionary<int, HashSet<DateOnly>>? years)
                 && years.TryGetValue(tradeDate.Year, out HashSet<DateOnly>? closed)
                 && closed.Contains(tradeDate));
    }

    /// <summary>Checks whether the file has an entry for an exchange and year.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="year">The year.</param>
    /// <returns>True when the year is listed, even if it has no holidays.</returns>
    public bool CoversYear(Exchange exchange, int year) =>
        _closedDays.TryGetValue(exchange, out IReadOnlyDictionary<int, HashSet<DateOnly>>? years) && years.ContainsKey(year);

    /// <summary>Lists the years the owner still has to add (spec section 5.4).</summary>
    /// <param name="today">The current IST date.</param>
    /// <param name="exchanges">The exchanges the bot watches.</param>
    /// <returns>One warning for every watched exchange that lacks the current or next year.</returns>
    public IReadOnlyList<string> CoverageWarnings(DateOnly today, IEnumerable<Exchange> exchanges)
    {
        ArgumentNullException.ThrowIfNull(exchanges);
        var warnings = new List<string>();

        foreach (Exchange exchange in exchanges.Distinct())
        {
            foreach (int year in new[] { today.Year, today.Year + 1 })
            {
                bool covered = _closedDays.TryGetValue(exchange, out IReadOnlyDictionary<int, HashSet<DateOnly>>? years) && years.ContainsKey(year);
                if (!covered)
                {
                    warnings.Add($"Holiday calendar has no {year} entry for {exchange}; until it is added, only weekends are skipped.");
                }
            }
        }

        return warnings;
    }

    private static Dictionary<int, HashSet<DateOnly>> ParseExchange(Exchange exchange, JsonElement element, List<string> errors)
    {
        var years = new Dictionary<int, HashSet<DateOnly>>();
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{exchange}: expected an object keyed by year.");
            return years;
        }

        foreach (JsonProperty yearEntry in element.EnumerateObject())
        {
            if (!int.TryParse(yearEntry.Name, NumberStyles.None, CultureInfo.InvariantCulture, out int year))
            {
                errors.Add($"{exchange}: '{yearEntry.Name}' is not a year.");
                continue;
            }

            var closed = new HashSet<DateOnly>();
            foreach (string listName in new[] { "holidays", "specialSessions" })
            {
                if (yearEntry.Value.ValueKind == JsonValueKind.Object && yearEntry.Value.TryGetProperty(listName, out JsonElement list))
                {
                    ParseDates($"{exchange} {year} {listName}", year, list, closed, errors);
                }
            }

            years[year] = closed;
        }

        return years;
    }

    private static void ParseDates(string where, int year, JsonElement list, HashSet<DateOnly> into, List<string> errors)
    {
        if (list.ValueKind != JsonValueKind.Array)
        {
            errors.Add($"{where}: expected an array of yyyy-MM-dd dates.");
            return;
        }

        foreach (JsonElement item in list.EnumerateArray())
        {
            string? text = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            if (text is null || !DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
            {
                errors.Add($"{where}: '{item}' is not a yyyy-MM-dd date.");
            }
            else if (date.Year != year)
            {
                errors.Add($"{where}: {text} is not in {year}.");
            }
            else
            {
                into.Add(date);
            }
        }
    }
}
