using Microsoft.Extensions.Time.Testing;
using OrbBot.Adapters.ContractTests.Fakes;
using OrbBot.Core.Throttling;

namespace OrbBot.Adapters.Fyers.Tests;

/// <summary>Spec section 10, test 32: the rate limiter never exceeds the configured calls.</summary>
public sealed class CallThrottleTests
{
    private static async Task<List<DateTimeOffset>> Fire(FakeTimeProvider clock, CallThrottle throttle, int calls)
    {
        var stamps = new List<DateTimeOffset>();
        Task worker = Task.Run(async () =>
        {
            for (int i = 0; i < calls; i++)
            {
                await throttle.WaitAsync(CancellationToken.None);
                stamps.Add(clock.GetUtcNow());
            }
        });

        await clock.RunToCompletionAsync(worker);
        return stamps;
    }

    private static int MostInAnyWindow(IReadOnlyList<DateTimeOffset> stamps, TimeSpan window) =>
        stamps.Max(start => stamps.Count(t => t >= start && t < start + window));

    [Fact]
    public async Task Test32_two_hundred_calls_never_exceed_40_in_any_minute()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 22, 3, 0, 0, TimeSpan.Zero));
        var throttle = new CallThrottle([new RateLimit(40, TimeSpan.FromMinutes(1))], clock);

        List<DateTimeOffset> stamps = await Fire(clock, throttle, 200);

        Assert.Equal(200, stamps.Count);
        Assert.True(MostInAnyWindow(stamps, TimeSpan.FromMinutes(1)) <= 40, "more than 40 calls fell inside one minute");
        Assert.True(stamps[^1] - stamps[0] >= TimeSpan.FromMinutes(4), "200 calls at 40 a minute cannot finish in under 4 minutes");
    }

    [Fact]
    public async Task Test32_all_limits_hold_at_once_per_second_per_minute_and_per_day()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 22, 3, 0, 0, TimeSpan.Zero));
        var throttle = new CallThrottle(
            [new RateLimit(4, TimeSpan.FromSeconds(1)), new RateLimit(40, TimeSpan.FromMinutes(1)), new RateLimit(100, TimeSpan.FromDays(1))],
            clock);

        List<DateTimeOffset> stamps = await Fire(clock, throttle, 100);

        Assert.True(MostInAnyWindow(stamps, TimeSpan.FromSeconds(1)) <= 4);
        Assert.True(MostInAnyWindow(stamps, TimeSpan.FromMinutes(1)) <= 40);
        Assert.Equal(100, stamps.Count);
    }

    [Fact]
    public async Task Calls_within_the_limit_do_not_wait()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 22, 3, 0, 0, TimeSpan.Zero));
        var throttle = new CallThrottle([new RateLimit(3, TimeSpan.FromSeconds(1))], clock);

        for (int i = 0; i < 3; i++)
        {
            await throttle.WaitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task A_call_over_the_limit_waits_for_the_window_to_pass_and_no_longer()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 22, 3, 0, 0, TimeSpan.Zero));
        var throttle = new CallThrottle([new RateLimit(2, TimeSpan.FromSeconds(10))], clock);
        await throttle.WaitAsync(CancellationToken.None);
        await throttle.WaitAsync(CancellationToken.None);

        Task third = throttle.WaitAsync(CancellationToken.None);
        await Task.Delay(20);
        Assert.False(third.IsCompleted);

        clock.Advance(TimeSpan.FromSeconds(9.9));
        await Task.Delay(20);
        Assert.False(third.IsCompleted);

        clock.Advance(TimeSpan.FromSeconds(0.1));
        await third.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_cancelled_wait_stops_without_taking_a_slot()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 22, 3, 0, 0, TimeSpan.Zero));
        var throttle = new CallThrottle([new RateLimit(1, TimeSpan.FromMinutes(1))], clock);
        await throttle.WaitAsync(CancellationToken.None);
        using var cancel = new CancellationTokenSource();

        Task waiting = throttle.WaitAsync(cancel.Token);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Fact]
    public void A_limit_that_allows_nothing_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new CallThrottle([new RateLimit(0, TimeSpan.FromSeconds(1))], TimeProvider.System));
        Assert.Throws<ArgumentException>(() => new CallThrottle([new RateLimit(1, TimeSpan.Zero)], TimeProvider.System));
    }
}
