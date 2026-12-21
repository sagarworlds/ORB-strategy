namespace OrbBot.Application.Live;

/// <summary>Waiting on <see cref="TimeProvider"/>, so every wait in live mode can be driven by a fake clock.</summary>
public static class ClockExtensions
{
    /// <summary>Waits for a span of time.</summary>
    /// <param name="clock">The clock.</param>
    /// <param name="span">How long; a non-positive span returns at once.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that completes after the wait.</returns>
    public static Task DelayAsync(this TimeProvider clock, TimeSpan span, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return span > TimeSpan.Zero ? Task.Delay(span, clock, ct) : Task.CompletedTask;
    }

    /// <summary>Waits until a moment.</summary>
    /// <param name="clock">The clock.</param>
    /// <param name="moment">The moment; one already passed returns at once.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that completes at that moment.</returns>
    public static Task DelayUntilAsync(this TimeProvider clock, DateTimeOffset moment, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return clock.DelayAsync(moment - clock.GetUtcNow(), ct);
    }
}
