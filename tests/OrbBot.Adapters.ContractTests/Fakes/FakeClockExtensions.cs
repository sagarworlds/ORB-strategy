using Microsoft.Extensions.Time.Testing;

namespace OrbBot.Adapters.ContractTests.Fakes;

/// <summary>Lets a test await code that waits on a <see cref="FakeTimeProvider"/>, by moving time forward until it finishes.</summary>
public static class FakeClockExtensions
{
    /// <summary>Advances the clock in steps until a task completes, then returns its outcome.</summary>
    /// <param name="clock">The fake clock the task is waiting on.</param>
    /// <param name="task">The task to finish.</param>
    /// <param name="step">How far to move time each turn.</param>
    /// <returns>A task that completes when <paramref name="task"/> has.</returns>
    public static async Task RunToCompletionAsync(this FakeTimeProvider clock, Task task, TimeSpan? step = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(task);

        // A bounded loop turns a task that can never finish into a failing test instead of a hang.
        for (int turns = 0; !task.IsCompleted; turns++)
        {
            if (turns > 200_000)
            {
                throw new TimeoutException("The task did not finish after 200,000 clock steps.");
            }

            clock.Advance(step ?? TimeSpan.FromSeconds(1));
            await Task.Delay(1);
        }

        await task;
    }

    /// <summary>Same as <see cref="RunToCompletionAsync(FakeTimeProvider, Task, TimeSpan?)"/> for a task with a result.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="clock">The fake clock.</param>
    /// <param name="task">The task to finish.</param>
    /// <param name="step">How far to move time each turn.</param>
    /// <returns>The task's result.</returns>
    public static async Task<T> RunToCompletionAsync<T>(this FakeTimeProvider clock, Task<T> task, TimeSpan? step = null)
    {
        await RunToCompletionAsync(clock, (Task)task, step);
        return await task;
    }
}
