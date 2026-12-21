namespace OrbBot.Core.Throttling;

/// <summary>
/// Holds callers back so a provider's rate limits are never exceeded (spec section 4.5). Several limits can apply at
/// once, such as per second, per minute and per day. It uses a sliding window, so the cap holds for every span of the
/// window's length, not just for fixed clock minutes. Time comes from <see cref="TimeProvider"/>, which makes the
/// behaviour testable without waiting.
/// </summary>
public sealed class CallThrottle
{
    private readonly TimeProvider _clock;
    private readonly List<(RateLimit Limit, Queue<DateTimeOffset> Calls)> _windows;
    private readonly object _gate = new();

    /// <summary>Creates a throttle.</summary>
    /// <param name="limits">The limits that all apply at once.</param>
    /// <param name="clock">The clock.</param>
    /// <exception cref="ArgumentException">A limit allows no calls or has an empty window.</exception>
    public CallThrottle(IEnumerable<RateLimit> limits, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        _windows = limits.Select(l => (l, new Queue<DateTimeOffset>())).ToList();

        if (_windows.Any(w => w.Limit.Calls < 1 || w.Limit.Window <= TimeSpan.Zero))
        {
            throw new ArgumentException("Every limit must allow at least one call per positive window.", nameof(limits));
        }
    }

    /// <summary>Waits until a call may be made, then records it. Call this immediately before each provider call.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that completes when the call may go ahead.</returns>
    public async Task WaitAsync(CancellationToken ct)
    {
        while (true)
        {
            TimeSpan wait = TryAcquire();
            if (wait <= TimeSpan.Zero)
            {
                return;
            }

            await Task.Delay(wait, _clock, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Takes a slot if every limit has one, otherwise reports how long until the earliest slot frees.</summary>
    private TimeSpan TryAcquire()
    {
        lock (_gate)
        {
            DateTimeOffset now = _clock.GetUtcNow();
            TimeSpan wait = TimeSpan.Zero;

            foreach ((RateLimit limit, Queue<DateTimeOffset> calls) in _windows)
            {
                // A call frees its slot exactly one window after it was made.
                while (calls.Count > 0 && calls.Peek() + limit.Window <= now)
                {
                    calls.Dequeue();
                }

                if (calls.Count >= limit.Calls)
                {
                    TimeSpan until = calls.Peek() + limit.Window - now;
                    wait = until > wait ? until : wait;
                }
            }

            if (wait > TimeSpan.Zero)
            {
                return wait;
            }

            foreach ((RateLimit _, Queue<DateTimeOffset> calls) in _windows)
            {
                calls.Enqueue(now);
            }

            return TimeSpan.Zero;
        }
    }
}
