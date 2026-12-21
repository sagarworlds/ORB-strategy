using OrbBot.Adapters.ContractTests.Fakes;
using OrbBot.Adapters.Csv;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Time;

namespace OrbBot.Adapters.ContractTests;

/// <summary>CSV format and storage behaviour specific to the Csv adapter (spec section 6).</summary>
public sealed class CsvCandleStoreTests : IDisposable
{
    private static readonly InstrumentRef Nifty = InstrumentRef.Spot(Underlying.Nifty);
    private static readonly DateOnly Dec22 = new(2026, 12, 22);
    private static readonly MonthRef December = new(2026, 12);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"orbbot-csv-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static Candle[] December5m(int count = 3) =>
        CandleFactory.Series(Underlying.Nifty, CandleInterval.FiveMinutes, Dec22, "09:15", count, 25_800m).ToArray();

    private string PathOf(string name) => Path.Combine(_directory, name);

    private void WriteFile(string name, params string[] lines)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllLines(PathOf(name), lines);
    }

    [Fact]
    public void A_candle_formats_to_the_documented_columns_with_the_IST_offset()
    {
        Candle candle = CandleFactory.Make(Underlying.Nifty, CandleInterval.FiveMinutes, Dec22, "09:15", 25_800m, 1_234);

        Assert.Equal("2026-12-22T09:15:00+05:30,25800,25803.35,25797.85,25801.10,1234", CsvCandleFormat.Format(candle));
        Assert.Equal("start_ist,open,high,low,close,volume", CsvCandleFormat.Header);
    }

    [Fact]
    public void A_candle_without_volume_leaves_the_column_empty_and_reads_back()
    {
        var candle = new Candle(Nifty, CandleInterval.FiveMinutes, Ist.At(Dec22, new TimeOnly(9, 15)), 100m, 101m, 99m, 100.5m);

        string line = CsvCandleFormat.Format(candle);

        Assert.EndsWith(",", line, StringComparison.Ordinal);
        Assert.True(CsvCandleFormat.TryParse(line, Nifty, CandleInterval.FiveMinutes, out Candle? parsed, out _));
        Assert.Equal(candle, parsed);
    }

    [Fact]
    public void A_UTC_start_is_written_as_IST()
    {
        Candle utc = CandleFactory.Make(Underlying.Nifty, CandleInterval.FiveMinutes, Dec22, "09:15", 25_800m) with { Start = Ist.At(Dec22, new TimeOnly(9, 15)).ToUniversalTime() };

        Assert.StartsWith("2026-12-22T09:15:00+05:30", CsvCandleFormat.Format(utc), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("2026-12-22T09:15:00+05:30,1,2,3", "6 fields")]
    [InlineData("22/12/2026 09:15,1,2,1,1,0", "not a time")]
    [InlineData("2026-12-22T03:45:00+00:00,1,2,1,1,0", "+05:30")]
    [InlineData("2026-12-22T09:15:00+05:30,abc,2,1,1,0", "not a price")]
    [InlineData("2026-12-22T09:15:00+05:30,1,2,1,1,-5", "not a volume")]
    public void A_bad_line_is_reported_with_what_is_wrong(string line, string fragment)
    {
        Assert.False(CsvCandleFormat.TryParse(line, Nifty, CandleInterval.FiveMinutes, out _, out string? error));
        Assert.Contains(fragment, error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_month_is_written_under_the_documented_file_name_and_reads_back()
    {
        var store = new CsvCandleStore(_directory);
        Candle[] candles = December5m();

        await store.WriteMonthAsync(Nifty, CandleInterval.FiveMinutes, December, candles, CancellationToken.None);

        Assert.True(File.Exists(PathOf("NIFTY_5m_2026-12.csv")));
        Assert.True(store.HasMonth(Nifty, CandleInterval.FiveMinutes, December));
        Assert.False(store.HasMonth(Nifty, CandleInterval.OneMinute, December));
        Assert.Equal("start_ist,open,high,low,close,volume", File.ReadLines(PathOf("NIFTY_5m_2026-12.csv")).First());
        IReadOnlyList<Candle> back = await store.GetCandlesAsync(Nifty, CandleInterval.FiveMinutes, Ist.At(Dec22, TimeOnly.MinValue), Ist.At(Dec22.AddDays(1), TimeOnly.MinValue), CancellationToken.None);
        Assert.Equal(candles, back);
    }

    [Fact]
    public async Task Writing_leaves_no_temporary_file_and_replaces_an_earlier_copy()
    {
        var store = new CsvCandleStore(_directory);
        await store.WriteMonthAsync(Nifty, CandleInterval.FiveMinutes, December, December5m(3), CancellationToken.None);
        await store.WriteMonthAsync(Nifty, CandleInterval.FiveMinutes, December, December5m(5), CancellationToken.None);

        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
        Assert.Equal(6, File.ReadAllLines(PathOf("NIFTY_5m_2026-12.csv")).Length);   // header + 5 candles
    }

    [Fact]
    public async Task A_candle_outside_the_month_is_refused_and_nothing_is_written()
    {
        var store = new CsvCandleStore(_directory);

        MarketDataException ex = await Assert.ThrowsAsync<MarketDataException>(() =>
            store.WriteMonthAsync(Nifty, CandleInterval.FiveMinutes, new MonthRef(2026, 11), December5m(), CancellationToken.None));

        Assert.Equal(MarketDataFailure.DataCorrupt, ex.Failure);
        Assert.False(store.HasMonth(Nifty, CandleInterval.FiveMinutes, new MonthRef(2026, 11)));
    }

    [Fact]
    public async Task Unsorted_or_duplicate_candles_are_refused()
    {
        var store = new CsvCandleStore(_directory);
        Candle[] candles = December5m();

        await Assert.ThrowsAsync<MarketDataException>(() => store.WriteMonthAsync(Nifty, CandleInterval.FiveMinutes, December, [candles[1], candles[0]], CancellationToken.None));
        await Assert.ThrowsAsync<MarketDataException>(() => store.WriteMonthAsync(Nifty, CandleInterval.FiveMinutes, December, [candles[0], candles[0]], CancellationToken.None));
    }

    [Fact]
    public async Task A_file_without_the_header_is_reported_as_corrupt()
    {
        WriteFile("NIFTY_5m_2026-12.csv", "2026-12-22T09:15:00+05:30,1,2,1,1,0");

        MarketDataException ex = await Assert.ThrowsAsync<MarketDataException>(() => ReadDecember());

        Assert.Equal(MarketDataFailure.DataCorrupt, ex.Failure);
        Assert.Contains("header", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_bad_line_is_reported_with_the_file_and_line_number()
    {
        WriteFile("NIFTY_5m_2026-12.csv", CsvCandleFormat.Header, "2026-12-22T09:15:00+05:30,25800,25803,25797,25801,0", "2026-12-22T09:20:00+05:30,oops,1,1,1,0");

        MarketDataException ex = await Assert.ThrowsAsync<MarketDataException>(() => ReadDecember());

        Assert.Contains("line 3", ex.Message, StringComparison.Ordinal);
        Assert.Contains("NIFTY_5m_2026-12.csv", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_inconsistent_candle_in_a_file_is_reported()
    {
        WriteFile("NIFTY_5m_2026-12.csv", CsvCandleFormat.Header, "2026-12-22T09:15:00+05:30,25900,25803,25797,25801,0");

        MarketDataException ex = await Assert.ThrowsAsync<MarketDataException>(() => ReadDecember());

        Assert.Contains("open is outside", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Out_of_order_lines_in_a_file_are_reported()
    {
        WriteFile("NIFTY_5m_2026-12.csv", CsvCandleFormat.Header, "2026-12-22T09:20:00+05:30,25800,25803,25797,25801,0", "2026-12-22T09:15:00+05:30,25800,25803,25797,25801,0");

        MarketDataException ex = await Assert.ThrowsAsync<MarketDataException>(() => ReadDecember());

        Assert.Contains("ascending", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_month_file_is_a_gap_not_an_error()
    {
        Directory.CreateDirectory(_directory);

        Assert.Empty(await ReadDecember());
    }

    [Fact]
    public async Task Blank_lines_are_ignored()
    {
        WriteFile("NIFTY_5m_2026-12.csv", CsvCandleFormat.Header, string.Empty, "2026-12-22T09:15:00+05:30,25800,25803,25797,25801,", string.Empty);

        Assert.Single(await ReadDecember());
    }

    [Fact]
    public void File_names_follow_instrument_interval_and_month()
    {
        Assert.Equal("NIFTY_1m_2026-01.csv", CsvLayout.FileName(Nifty, CandleInterval.OneMinute, new MonthRef(2026, 1)));
        Assert.Equal("SENSEX_15m_2026-12.csv", CsvLayout.FileName(InstrumentRef.Spot(Underlying.Sensex), CandleInterval.FifteenMinutes, December));
    }

    [Theory]
    [InlineData("1m", CandleInterval.OneMinute)]
    [InlineData("5M", CandleInterval.FiveMinutes)]
    [InlineData("15m", CandleInterval.FifteenMinutes)]
    public void Interval_codes_are_read_case_insensitively(string code, CandleInterval expected)
    {
        Assert.True(CsvLayout.TryParseInterval(code, out CandleInterval interval));
        Assert.Equal(expected, interval);
    }

    [Fact]
    public void An_unknown_interval_code_is_rejected()
    {
        Assert.False(CsvLayout.TryParseInterval("30m", out _));
    }

    [Fact]
    public void A_code_that_could_escape_the_folder_is_refused()
    {
        var sneaky = InstrumentRef.Spot(new Underlying("../evil", Exchange.Nse, InstrumentKind.Index));

        MarketDataException ex = Assert.Throws<MarketDataException>(() => CsvLayout.FileName(sneaky, CandleInterval.FiveMinutes, December));

        Assert.Equal(MarketDataFailure.InvalidRequest, ex.Failure);
    }

    [Fact]
    public void Only_spot_indices_are_stored()
    {
        var future = new InstrumentRef(new Underlying("CRUDEOIL", Exchange.Mcx, InstrumentKind.Future), InstrumentKind.Future, new DateOnly(2026, 12, 19));

        Assert.Equal(MarketDataFailure.InvalidRequest, Assert.Throws<MarketDataException>(() => CsvLayout.FileName(future, CandleInterval.FiveMinutes, December)).Failure);
    }

    private Task<IReadOnlyList<Candle>> ReadDecember() =>
        new CsvCandleStore(_directory).GetCandlesAsync(Nifty, CandleInterval.FiveMinutes, Ist.At(Dec22, TimeOnly.MinValue), Ist.At(Dec22.AddDays(1), TimeOnly.MinValue), CancellationToken.None);
}
