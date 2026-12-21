namespace OrbBot.Adapters.ContractTests.Fakes;

/// <summary>
/// A clock for driving a whole trading day in milliseconds. Time stands still until the code under test is waiting on a
/// timer, then jumps straight to that timer's moment. Every "now" the code reads is therefore exact and repeatable.
/// It assumes the code under test waits on one timer at a time, which the live session does.
/// </summary>
public sealed class JumpingClock : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<JumpTimer> _timers = [];
    private DateTimeOffset _now;

    /// <summary>Creates the clock at a starting moment.</summary>
    public JumpingClock(DateTimeOffset start)
    {
        _now = start;
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new JumpTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>Jumps time forward until the task completes.</summary>
    public Task RunAsync(Task task) => RunUntilAsync(task, DateTimeOffset.MaxValue);

    /// <summary>Jumps time forward until the task completes or the next timer is at or after <paramref name="until"/>.</summary>
    public async Task RunUntilAsync(Task task, DateTimeOffset until)
    {
        for (int jumps = 0; !task.IsCompleted; )
        {
            JumpTimer? next;
            lock (_gate)
            {
                next = _timers.OrderBy(t => t.Due).FirstOrDefault();
                if (next is not null && next.Due >= until)
                {
                    _now = until > _now ? until : _now;
                    return;
                }

                if (next is not null)
                {
                    _now = next.Due > _now ? next.Due : _now;
                    _timers.Remove(next);
                }
            }

            if (next is null)
            {
                // The code under test is between waits; let it run on.
                await Task.Delay(1);
                continue;
            }

            if (++jumps > 2_000_000)
            {
                throw new TimeoutException("The code under test never finished.");
            }

            next.Fire();
            await Task.Yield();
        }

        await task;
    }

    private sealed class JumpTimer(JumpingClock clock, TimerCallback callback, object? state) : ITimer
    {
        public DateTimeOffset Due { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock._gate)
            {
                clock._timers.Remove(this);
                if (dueTime != Timeout.InfiniteTimeSpan)
                {
                    Due = clock._now + dueTime;
                    clock._timers.Add(this);
                }
            }

            return true;
        }

        public void Fire() => callback(state);

        public void Dispose()
        {
            lock (clock._gate)
            {
                clock._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
