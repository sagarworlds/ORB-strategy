using OrbBot.Application.Live;
using OrbBot.Core.Domain;

namespace OrbBot.Application.Execution;

/// <summary>
/// What the live session asks of order handling. In alerts-only mode nothing is ordered; otherwise orders go to the simulated
/// executor or a broker's. The session does not know which it has.
/// </summary>
public interface IExecutionGateway
{
    /// <summary>Decides how many lots to trade for a signal.</summary>
    /// <param name="signal">The accepted signal.</param>
    /// <param name="plan">The option plan, with its price.</param>
    /// <param name="day">The trading date.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The lots to trade. 0 means no order will be placed for this signal; the reason has already been alerted and journaled.</returns>
    Task<int> SizeAsync(Signal signal, OptionPlan plan, DateOnly day, CancellationToken ct);

    /// <summary>Places the entry order, once per signal, however many times it is called.</summary>
    /// <param name="signal">The accepted signal.</param>
    /// <param name="plan">The option plan.</param>
    /// <param name="lots">The lots from <see cref="SizeAsync"/>.</param>
    /// <param name="day">The trading date.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that completes when the entry has been handled.</returns>
    Task EnterAsync(Signal signal, OptionPlan plan, int lots, DateOnly day, CancellationToken ct);

    /// <summary>Places the exit order for an exit the exit engine decided.</summary>
    /// <param name="signal">The traded signal.</param>
    /// <param name="fill">The exit.</param>
    /// <param name="fillIndex">The position of this exit among the trade's exits, so each exit order has its own stable id.</param>
    /// <param name="tradeClosed">True when this exit closes the whole trade.</param>
    /// <param name="day">The trading date.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that completes when the exit has been handled.</returns>
    Task ExitAsync(Signal signal, ExitFill fill, int fillIndex, bool tradeClosed, DateOnly day, CancellationToken ct);

    /// <summary>
    /// Sells everything still held when the exit engine cannot act because no index price can be read: the time exit and the
    /// kill switch must not depend on the price feed.
    /// </summary>
    /// <param name="signal">The traded signal.</param>
    /// <param name="reason">Why the position is being closed.</param>
    /// <param name="day">The trading date.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that completes when the sale has been handled.</returns>
    Task FlattenAsync(Signal signal, ExitReason reason, DateOnly day, CancellationToken ct);

    /// <summary>Keeps any broker-side safety net matching the open position and the current stop level. Called while a trade is open.</summary>
    /// <param name="signal">The traded signal.</param>
    /// <param name="stopLevel">The trade's current index stop level.</param>
    /// <param name="day">The trading date.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that completes when the check is done.</returns>
    Task ProtectAsync(Signal signal, decimal stopLevel, DateOnly day, CancellationToken ct);

    /// <summary>On start, restores the executor from the journal and reconciles the two before any action (spec section 8).</summary>
    /// <param name="day">The trading date.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that completes when the executor and the journal agree, or the problem was reported.</returns>
    Task ReconcileAsync(DateOnly day, CancellationToken ct);
}

/// <summary>Alerts-only mode: nothing is ordered, and the configured lots are used for the alert's trade.</summary>
public sealed class NoExecutionGateway : IExecutionGateway
{
    private readonly int _lots;

    /// <summary>Creates the gateway.</summary>
    /// <param name="lots">The configured lots.</param>
    public NoExecutionGateway(int lots)
    {
        _lots = lots;
    }

    /// <inheritdoc />
    public Task<int> SizeAsync(Signal signal, OptionPlan plan, DateOnly day, CancellationToken ct) => Task.FromResult(_lots);

    /// <inheritdoc />
    public Task EnterAsync(Signal signal, OptionPlan plan, int lots, DateOnly day, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task ExitAsync(Signal signal, ExitFill fill, int fillIndex, bool tradeClosed, DateOnly day, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task ReconcileAsync(DateOnly day, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task FlattenAsync(Signal signal, ExitReason reason, DateOnly day, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task ProtectAsync(Signal signal, decimal stopLevel, DateOnly day, CancellationToken ct) => Task.CompletedTask;
}
