using Microsoft.Extensions.Logging.Abstractions;
using OrbBot.Application.Live;
using OrbBot.Application.Tests.Fakes;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Time;

namespace OrbBot.Application.Tests.Live;

/// <summary>Spec section 5.2: ask at close + 3 s, retry every 2 s for up to 30 s, never use a forming candle.</summary>
public sealed class CandleFetcherTests
{
    private static DateTimeOffset At(string hm) => Ist.At(LiveDay.Date, TimeOnly.Parse(hm, System.Globalization.CultureInfo.InvariantCulture));

    private static (CandleFetcher Fetcher, ReplayCandleSource Source, JumpingClock Clock) Create(string now)
    {
        var clock = new JumpingClock(At(now));
        var source = new ReplayCandleSource(clock, LiveDay.Nifty());
        var options = new LiveOptions();
        var alerts = new AlertService(new RecordingNotifier(clock), new JournalWriter(new InMemoryJournal(), clock), clock, options, NullLogger<AlertService>.Instance);
        return (new CandleFetcher(source, clock, options, new FailureTracker(options, alerts), NullLogger<CandleFetcher>.Instance), source, clock);
    }

    [Fact]
    public async Task A_closed_candle_is_returned_at_once()
    {
        (CandleFetcher fetcher, ReplayCandleSource source, JumpingClock clock) = Create("10:05");

        CandleFetch fetch = await clock.RunToCompletion(fetcher.FetchAsync(Underlying.Nifty, CandleInterval.FiveMinutes, At("10:00"), LiveDay.Date, CancellationToken.None));

        Assert.Equal(FetchOutcome.Found, fetch.Outcome);
        Assert.Equal(At("10:00"), fetch.Candle!.Start);
        Assert.Equal(1, source.Calls);
    }

    [Fact]
    public async Task A_candle_that_has_not_closed_is_never_used_even_if_the_source_hands_it_over()
    {
        (CandleFetcher fetcher, ReplayCandleSource source, JumpingClock clock) = Create("10:02");
        source.IncludeForming = true;   // the candle 10:00-10:05 exists in the data but is still forming

        CandleFetch fetch = await clock.RunToCompletion(fetcher.FetchAsync(Underlying.Nifty, CandleInterval.FiveMinutes, At("10:00"), LiveDay.Date, CancellationToken.None));

        Assert.Equal(FetchOutcome.Late, fetch.Outcome);
        Assert.Null(fetch.Candle);
    }

    [Fact]
    public async Task A_missing_candle_is_asked_for_every_two_seconds_for_thirty_seconds_then_given_up()
    {
        (CandleFetcher fetcher, ReplayCandleSource source, JumpingClock clock) = Create("10:05");
        source.Withheld.Add(("NIFTY", CandleInterval.FiveMinutes, "10:00"));
        DateTimeOffset start = clock.GetUtcNow();

        CandleFetch fetch = await clock.RunToCompletion(fetcher.FetchAsync(Underlying.Nifty, CandleInterval.FiveMinutes, At("10:00"), LiveDay.Date, CancellationToken.None));

        Assert.Equal(FetchOutcome.Late, fetch.Outcome);
        Assert.Equal(start + TimeSpan.FromSeconds(30), clock.GetUtcNow());
        Assert.Equal(16, source.Calls);   // at 0, 2, 4 ... 30 seconds
    }

    [Fact]
    public async Task A_login_failure_is_reported_so_the_session_can_wait_for_the_owner()
    {
        (CandleFetcher fetcher, ReplayCandleSource source, JumpingClock clock) = Create("10:05");
        source.FailOnCall = _ => new MarketDataException(MarketDataFailure.LoginRequired, "token expired");

        CandleFetch fetch = await clock.RunToCompletion(fetcher.FetchAsync(Underlying.Nifty, CandleInterval.FiveMinutes, At("10:00"), LiveDay.Date, CancellationToken.None));

        Assert.Equal(FetchOutcome.LoginRequired, fetch.Outcome);
        Assert.Equal(1, source.Calls);
    }
}

internal static class JumpingClockExtensions
{
    /// <summary>Runs a task that returns a value on the jumping clock.</summary>
    public static async Task<T> RunToCompletion<T>(this JumpingClock clock, Task<T> task)
    {
        await clock.RunAsync(task);
        return await task;
    }
}
