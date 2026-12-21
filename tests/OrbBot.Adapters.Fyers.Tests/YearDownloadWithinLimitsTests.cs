using Microsoft.Extensions.Logging.Abstractions;
using OrbBot.Adapters.ContractTests.Fakes;
using OrbBot.Adapters.Csv;
using OrbBot.Application.Downloading;
using OrbBot.Core.Domain;
using OrbBot.Core.Throttling;
using OrbBot.Core.Time;

namespace OrbBot.Adapters.Fyers.Tests;

/// <summary>
/// Phase 2 acceptance: a year of NIFTY and SENSEX candles downloads within the rate limits, and can resume. Runs the real
/// downloader, Fyers client, throttle and CSV store against a fake server on a fake clock, so no network and no waiting.
/// </summary>
public sealed class YearDownloadWithinLimitsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"orbbot-year-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static IEnumerable<Candle> TradingYear(Underlying underlying)
    {
        for (DateOnly day = new(2026, 1, 1); day.Year == 2026; day = day.AddDays(1))
        {
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                continue;
            }

            foreach (Candle c in CandleFactory.Series(underlying, CandleInterval.FifteenMinutes, day, "09:15", 25, 25_000m))
            {
                yield return c;
            }

            foreach (Candle c in CandleFactory.Series(underlying, CandleInterval.FiveMinutes, day, "09:15", 75, 25_000m))
            {
                yield return c;
            }

            foreach (Candle c in CandleFactory.Series(underlying, CandleInterval.OneMinute, day, "09:15", 375, 25_000m))
            {
                yield return c;
            }
        }
    }

    private static async Task<DownloadSummary> RunAsync(JumpingClock clock, Task<DownloadSummary> task)
    {
        await clock.RunAsync(task);
        return await task;
    }

    [Fact]
    public async Task A_year_of_NIFTY_and_SENSEX_in_three_intervals_downloads_within_the_limits_and_resumes()
    {
        var clock = new JumpingClock(new DateTimeOffset(2027, 1, 15, 4, 0, 0, TimeSpan.Zero));
        Candle[] seed = [.. TradingYear(Underlying.Nifty), .. TradingYear(Underlying.Sensex)];
        var handler = new RecordedFyersHandler(seed, clock);
        var options = new FyersOptions { AppId = "app", AccessToken = "token", MaxCallsPerSecond = 4, MaxCallsPerMinute = 40, MaxCallsPerDay = 4_500 };
        var client = new FyersHistoryClient(new HttpClient(handler), options, new CallThrottle(options.RateLimits(), clock), clock, NullLogger<FyersHistoryClient>.Instance);
        var store = new CsvCandleStore(_directory);
        var downloader = new CandleDownloader(client, store, clock, NullLogger<CandleDownloader>.Instance);

        foreach (Underlying underlying in new[] { Underlying.Nifty, Underlying.Sensex })
        {
            foreach (CandleInterval interval in new[] { CandleInterval.OneMinute, CandleInterval.FiveMinutes, CandleInterval.FifteenMinutes })
            {
                var request = new DownloadRequest(InstrumentRef.Spot(underlying), interval, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31));
                DownloadSummary summary = await RunAsync(clock, downloader.DownloadAsync(request, CancellationToken.None));
                Assert.Equal(12, summary.Months.Count(m => m.Outcome == DownloadMonthOutcome.Downloaded));
            }
        }

        // 2 underlyings x 3 intervals x 12 months, one request each, never more than the limits allow.
        Assert.Equal(72, handler.Requests.Count);
        DateTimeOffset[] stamps = handler.Requests.Select(r => r.At).ToArray();
        Assert.True(stamps.Max(s => stamps.Count(t => t >= s && t < s + TimeSpan.FromMinutes(1))) <= 40, "more than 40 calls in one minute");
        Assert.True(stamps.Max(s => stamps.Count(t => t >= s && t < s + TimeSpan.FromSeconds(1))) <= 4, "more than 4 calls in one second");

        Assert.Equal(72, Directory.GetFiles(_directory, "*.csv").Length);
        int stored = 0;
        foreach (string file in Directory.GetFiles(_directory, "*.csv"))
        {
            stored += File.ReadAllLines(file).Length - 1;
        }

        Assert.Equal(seed.Length, stored);

        // Run it all again: every month is stored, so nothing is fetched.
        int callsBefore = handler.Requests.Count;
        var again = new DownloadRequest(InstrumentRef.Spot(Underlying.Nifty), CandleInterval.FiveMinutes, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31));
        DownloadSummary resumed = await RunAsync(clock, downloader.DownloadAsync(again, CancellationToken.None));
        Assert.All(resumed.Months, m => Assert.Equal(DownloadMonthOutcome.SkippedExisting, m.Outcome));
        Assert.Equal(callsBefore, handler.Requests.Count);
    }
}
