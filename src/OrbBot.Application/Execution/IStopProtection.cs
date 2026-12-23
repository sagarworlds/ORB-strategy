using OrbBot.Core.Domain;

namespace OrbBot.Application.Execution;

/// <summary>A resting stop at the broker that protects a real position if the bot dies. Paper trading has none.</summary>
public interface IStopProtection
{
    /// <summary>Writes down the option price and delta at entry, from which the stop's price is estimated later, restarts included.</summary>
    /// <param name="day">The trading date.</param>
    /// <param name="optionPrice">The option's price when the signal completed.</param>
    /// <param name="delta">The option delta.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that completes when it is journaled.</returns>
    Task RememberAsync(DateOnly day, decimal optionPrice, decimal delta, CancellationToken ct);

    /// <summary>Makes sure a resting stop covers exactly the lots held, at the current stop level. Safe to call repeatedly.</summary>
    /// <param name="signal">The traded signal.</param>
    /// <param name="stopLevel">The trade's current index stop level.</param>
    /// <param name="day">The trading date.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that completes when the stop is in place, or the owner has been told it is not.</returns>
    Task EnsureAsync(Signal signal, decimal stopLevel, DateOnly day, CancellationToken ct);

    /// <summary>Cancels the resting stop so the bot can sell. A stop that already sold is recorded as a sale.</summary>
    /// <param name="day">The trading date.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>
    /// False when it could not be confirmed that no stop is resting. Selling then could leave the account short, so the caller
    /// must not sell.
    /// </returns>
    Task<bool> ReleaseAsync(DateOnly day, CancellationToken ct);

    /// <summary>Checks whether the resting stop has triggered, and tells the owner if it has.</summary>
    /// <param name="day">The trading date.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True when the stop sold something since the last check.</returns>
    Task<bool> CheckAsync(DateOnly day, CancellationToken ct);
}

/// <summary>No broker-side stop: paper trading, or the owner turned it off.</summary>
public sealed class NoStopProtection : IStopProtection
{
    /// <inheritdoc />
    public Task RememberAsync(DateOnly day, decimal optionPrice, decimal delta, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task EnsureAsync(Signal signal, decimal stopLevel, DateOnly day, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task<bool> ReleaseAsync(DateOnly day, CancellationToken ct) => Task.FromResult(true);

    /// <inheritdoc />
    public Task<bool> CheckAsync(DateOnly day, CancellationToken ct) => Task.FromResult(false);
}
