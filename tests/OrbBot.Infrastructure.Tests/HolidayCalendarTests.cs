using OrbBot.Core.Domain;
using OrbBot.Infrastructure.Calendar;

namespace OrbBot.Infrastructure.Tests;

/// <summary>Spec section 10, test 22 against the real calendar, plus the file-format guarantees of section 5.4.</summary>
public sealed class HolidayCalendarTests
{
    private const string Json = """
        {
          "NSE": { "2026": { "holidays": ["2026-12-25"], "specialSessions": ["2026-11-08"] } },
          "BSE": { "2026": { "holidays": ["2026-12-25", "2026-12-24"], "specialSessions": [] } }
        }
        """;

    private static HolidayCalendar Calendar(string json = Json)
    {
        LoadResult<HolidayCalendar> result = HolidayCalendar.Parse(json);
        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        return result.Value!;
    }

    [Theory]
    [InlineData("2026-12-26")]   // Saturday
    [InlineData("2026-12-27")]   // Sunday
    public void Test22_weekends_are_not_trading_days(string date)
    {
        Assert.False(Calendar().IsTradingDay(Exchange.Nse, DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void Test22_an_exchange_holiday_is_not_a_trading_day()
    {
        Assert.False(Calendar().IsTradingDay(Exchange.Nse, new DateOnly(2026, 12, 25)));
    }

    [Fact]
    public void Test22_a_special_session_is_not_a_trading_day_for_the_bot()
    {
        // 8 Nov 2026 is a Sunday; the point is that a listed special session is excluded even on a weekday.
        var json = """{ "NSE": { "2026": { "holidays": [], "specialSessions": ["2026-11-10"] } } }""";

        Assert.False(Calendar(json).IsTradingDay(Exchange.Nse, new DateOnly(2026, 11, 10)));
        Assert.True(Calendar(json).IsTradingDay(Exchange.Nse, new DateOnly(2026, 11, 11)));
    }

    [Fact]
    public void An_ordinary_weekday_is_a_trading_day()
    {
        Assert.True(Calendar().IsTradingDay(Exchange.Nse, new DateOnly(2026, 12, 22)));
    }

    [Fact]
    public void Exchanges_have_independent_holidays()
    {
        HolidayCalendar calendar = Calendar();

        Assert.True(calendar.IsTradingDay(Exchange.Nse, new DateOnly(2026, 12, 24)));
        Assert.False(calendar.IsTradingDay(Exchange.Bse, new DateOnly(2026, 12, 24)));
    }

    [Fact]
    public void A_year_the_file_does_not_cover_skips_only_weekends_and_is_reported_as_missing()
    {
        HolidayCalendar calendar = Calendar();

        Assert.True(calendar.IsTradingDay(Exchange.Nse, new DateOnly(2027, 1, 26)));
        Assert.False(calendar.IsTradingDay(Exchange.Nse, new DateOnly(2027, 1, 23)));   // Saturday

        IReadOnlyList<string> warnings = calendar.CoverageWarnings(new DateOnly(2026, 12, 21), [Exchange.Nse, Exchange.Bse]);
        Assert.Equal(2, warnings.Count);
        Assert.All(warnings, w => Assert.Contains("2027", w, StringComparison.Ordinal));
    }

    [Fact]
    public void Full_coverage_of_the_current_and_next_year_gives_no_warnings()
    {
        HolidayCalendar calendar = Calendar("""{ "NSE": { "2026": { "holidays": [] }, "2027": { "holidays": [] } } }""");

        Assert.Empty(calendar.CoverageWarnings(new DateOnly(2026, 6, 1), [Exchange.Nse]));
    }

    [Fact]
    public void An_exchange_missing_from_the_file_is_reported_for_both_years()
    {
        HolidayCalendar calendar = Calendar("""{ "NSE": { "2026": {}, "2027": {} } }""");

        Assert.Equal(2, calendar.CoverageWarnings(new DateOnly(2026, 6, 1), [Exchange.Bse]).Count);
    }

    [Theory]
    [InlineData("""{ "NYSE": {} }""", "Unknown exchange")]
    [InlineData("""{ "NSE": { "twenty": {} } }""", "not a year")]
    [InlineData("""{ "NSE": { "2026": { "holidays": ["25/12/2026"] } } }""", "yyyy-MM-dd")]
    [InlineData("""{ "NSE": { "2026": { "holidays": ["2027-01-26"] } } }""", "not in 2026")]
    [InlineData("""{ "NSE": { "2026": { "holidays": "2026-12-25" } } }""", "array")]
    [InlineData("""{ "NSE": [] }""", "keyed by year")]
    [InlineData("[]", "JSON object")]
    [InlineData("{ not json", "not valid JSON")]
    public void A_malformed_file_is_reported_with_what_is_wrong(string json, string fragment)
    {
        LoadResult<HolidayCalendar> result = HolidayCalendar.Parse(json);

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, e => e.Contains(fragment, StringComparison.Ordinal));
    }

    [Fact]
    public void Every_problem_in_a_file_is_reported_in_one_pass()
    {
        LoadResult<HolidayCalendar> result = HolidayCalendar.Parse("""{ "NYSE": {}, "NSE": { "2026": { "holidays": ["nope", "2025-01-01"] } } }""");

        Assert.Equal(3, result.Errors.Count);
    }

    [Fact]
    public void A_missing_file_says_how_to_create_it()
    {
        LoadResult<HolidayCalendar> result = HolidayCalendar.LoadFile(Path.Combine(Path.GetTempPath(), "orbbot-missing", "holidays.json"));

        Assert.False(result.IsSuccess);
        Assert.Contains("holidays.example.json", Assert.Single(result.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_on_disk_is_read()
    {
        string path = Path.Combine(Path.GetTempPath(), $"orbbot-holidays-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, Json);
        try
        {
            LoadResult<HolidayCalendar> result = HolidayCalendar.LoadFile(path);

            Assert.True(result.IsSuccess);
            Assert.False(result.Value!.IsTradingDay(Exchange.Nse, new DateOnly(2026, 12, 25)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void The_shipped_example_file_parses_and_ignores_its_comment_key()
    {
        LoadResult<HolidayCalendar> result = HolidayCalendar.LoadFile(RepoPaths.Of("config/holidays.example.json"));

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        Assert.False(result.Value!.IsTradingDay(Exchange.Bse, new DateOnly(2027, 1, 26)));
    }
}
