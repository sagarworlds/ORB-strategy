using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using OrbBot.Application.Downloading;
using OrbBot.Application.Tests.Fakes;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Time;

namespace OrbBot.Application.Tests;

/// <summary>The downloader copies history month by month, can resume, and never stores a candle that is still forming.</summary>
public sealed class CandleDownloaderTests
{
    private static readonly InstrumentRef Nifty = InstrumentRef.Spot(Underlying.Nifty);

    // 23 December 2026, 08:30 IST: the current month is December, earlier months are finished.
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 23, 3, 0, 0, TimeSpan.Zero));
    private readonly InMemoryArchive _archive = new();

    private static Candle FiveMin(DateOnly date, string start) =>
        Days.Candle(Underlying.Nifty, CandleInterval.FiveMinutes, date, start, 25_800m, 25_810m, 25_790m, 25_805m);

    private static IEnumerable<Candle> OnePerMonth() =>
        [FiveMin(new DateOnly(2026, 10, 15), "09:15"), FiveMin(new DateOnly(2026, 11, 16), "09:15"), FiveMin(new DateOnly(2026, 12, 22), "09:15")];

    private CandleDownloader Downloader(InMemoryCandleSource source, TimeProvider? clock = null) => new(source, _archive, clock ?? _clock, NullLogger<CandleDownloader>.Instance);

    private static DownloadRequest Request(DateOnly from, DateOnly to, bool force = false) => new(Nifty, CandleInterval.FiveMinutes, from, to, force);

    [Fact]
    public async Task Each_month_in_the_range_is_fetched_and_stored_once()
    {
        var source = new InMemoryCandleSource(OnePerMonth());

        DownloadSummary summary = await Downloader(source).DownloadAsync(Request(new DateOnly(2026, 10, 1), new DateOnly(2026, 12, 31)), CancellationToken.None);

        Assert.Equal([new MonthRef(2026, 10), new MonthRef(2026, 11), new MonthRef(2026, 12)], summary.Months.Select(m => m.Month).ToArray());
        Assert.All(summary.Months, m => Assert.Equal((DownloadMonthOutcome.Downloaded, 1), (m.Outcome, m.Candles)));
        Assert.Equal(3, source.Requests.Count);
        Assert.Equal(3, _archive.Writes.Count);
    }

    [Fact]
    public async Task A_finished_month_that_is_already_stored_is_skipped_so_an_interrupted_download_resumes()
    {
        var source = new InMemoryCandleSource(OnePerMonth());
        await Downloader(source).DownloadAsync(Request(new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 30)), CancellationToken.None);
        source.Requests.Clear();

        DownloadSummary again = await Downloader(source).DownloadAsync(Request(new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 30)), CancellationToken.None);

        Assert.All(again.Months, m => Assert.Equal(DownloadMonthOutcome.SkippedExisting, m.Outcome));
        Assert.Empty(source.Requests);
    }

    [Fact]
    public async Task The_current_month_is_always_fetched_again_because_it_is_not_complete()
    {
        var source = new InMemoryCandleSource(OnePerMonth());
        var request = Request(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31));
        await Downloader(source).DownloadAsync(request, CancellationToken.None);

        DownloadSummary again = await Downloader(source).DownloadAsync(request, CancellationToken.None);

        Assert.Equal(DownloadMonthOutcome.Downloaded, Assert.Single(again.Months).Outcome);
        Assert.Equal(2, source.Requests.Count);
    }

    [Fact]
    public async Task The_current_month_is_requested_only_up_to_today()
    {
        var source = new InMemoryCandleSource(OnePerMonth());

        await Downloader(source).DownloadAsync(Request(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31)), CancellationToken.None);

        (_, _, DateTimeOffset from, DateTimeOffset to) = Assert.Single(source.Requests);
        Assert.Equal(Ist.At(new DateOnly(2026, 12, 1), TimeOnly.MinValue), from);
        Assert.Equal(Ist.At(new DateOnly(2026, 12, 24), TimeOnly.MinValue), to);
    }

    [Fact]
    public async Task Force_fetches_stored_months_again()
    {
        var source = new InMemoryCandleSource(OnePerMonth());
        await Downloader(source).DownloadAsync(Request(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)), CancellationToken.None);

        DownloadSummary forced = await Downloader(source).DownloadAsync(Request(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), force: true), CancellationToken.None);

        Assert.Equal(DownloadMonthOutcome.Downloaded, Assert.Single(forced.Months).Outcome);
    }

    [Fact]
    public async Task A_whole_month_is_stored_even_when_only_part_of_it_was_asked_for()
    {
        var source = new InMemoryCandleSource([FiveMin(new DateOnly(2026, 10, 2), "09:15"), FiveMin(new DateOnly(2026, 10, 28), "09:15")]);

        await Downloader(source).DownloadAsync(Request(new DateOnly(2026, 10, 10), new DateOnly(2026, 10, 12)), CancellationToken.None);

        Assert.Equal(2, _archive.Months.Single().Value.Count);
    }

    [Fact]
    public async Task A_candle_that_has_not_closed_yet_is_not_stored()
    {
        var clock = new FakeTimeProvider(Ist.At(new DateOnly(2026, 12, 22), new TimeOnly(9, 32)));   // 09:30-09:35 is still forming
        var source = new InMemoryCandleSource([FiveMin(new DateOnly(2026, 12, 22), "09:25"), FiveMin(new DateOnly(2026, 12, 22), "09:30")]);

        DownloadSummary summary = await Downloader(source, clock).DownloadAsync(Request(new DateOnly(2026, 12, 22), new DateOnly(2026, 12, 22)), CancellationToken.None);

        Assert.Equal(1, Assert.Single(summary.Months).Candles);
        Assert.Equal(Ist.At(new DateOnly(2026, 12, 22), new TimeOnly(9, 25)), _archive.Months.Single().Value.Single().Start);
    }

    [Fact]
    public async Task A_month_with_no_candles_stores_nothing_and_is_reported()
    {
        var source = new InMemoryCandleSource([]);

        DownloadSummary summary = await Downloader(source).DownloadAsync(Request(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)), CancellationToken.None);

        Assert.Equal(DownloadMonthOutcome.NoData, Assert.Single(summary.Months).Outcome);
        Assert.Empty(_archive.Writes);
    }

    [Fact]
    public async Task A_month_that_has_not_started_is_not_requested()
    {
        var source = new InMemoryCandleSource([]);

        DownloadSummary summary = await Downloader(source).DownloadAsync(Request(new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31)), CancellationToken.None);

        Assert.Equal(DownloadMonthOutcome.NotYetAvailable, Assert.Single(summary.Months).Outcome);
        Assert.Empty(source.Requests);
    }

    [Fact]
    public async Task A_failure_keeps_the_months_already_stored_and_surfaces_the_error()
    {
        var source = new InMemoryCandleSource(OnePerMonth())
        {
            FailOnRequest = n => n == 2 ? new MarketDataException(MarketDataFailure.LoginRequired, "token expired") : null,
        };

        MarketDataException ex = await Assert.ThrowsAsync<MarketDataException>(() =>
            Downloader(source).DownloadAsync(Request(new DateOnly(2026, 10, 1), new DateOnly(2026, 12, 31)), CancellationToken.None));

        Assert.Equal(MarketDataFailure.LoginRequired, ex.Failure);
        Assert.Equal([new MonthRef(2026, 10)], _archive.Writes);
    }

    [Fact]
    public async Task An_end_date_before_the_start_date_is_refused()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Downloader(new InMemoryCandleSource([])).DownloadAsync(Request(new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 1)), CancellationToken.None));
    }

    [Fact]
    public async Task Cancellation_stops_before_the_next_month()
    {
        using var cancel = new CancellationTokenSource();
        var source = new InMemoryCandleSource(OnePerMonth());
        source.FailOnRequest = n =>
        {
            if (n == 1)
            {
                cancel.Cancel();
            }

            return null;
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Downloader(source).DownloadAsync(Request(new DateOnly(2026, 10, 1), new DateOnly(2026, 12, 31)), cancel.Token));

        Assert.Single(source.Requests);
    }
}
