using OrbBot.Core.Domain;

namespace OrbBot.Core.Ports;

/// <summary>Places and tracks orders. Implementations live in adapter projects: the paper executor, and brokers later.</summary>
public interface IOrderExecutor
{
    /// <summary>Places an order.</summary>
    /// <param name="request">The order.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>
    /// The outcome. Idempotent on <see cref="OrderRequest.ClientOrderId"/>: sending an id again returns the original
    /// outcome with <see cref="OrderResult.IsDuplicate"/> set and never creates a second order.
    /// </returns>
    Task<OrderResult> PlaceAsync(OrderRequest request, CancellationToken ct);

    /// <summary>Cancels an order that has not filled.</summary>
    /// <param name="brokerOrderId">The executor's id for the order.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The outcome; an order that already filled or is unknown is reported, not an error.</returns>
    Task<OrderResult> CancelAsync(string brokerOrderId, CancellationToken ct);

    /// <summary>Lists the positions currently open. Called on start, before any action, to reconcile with the journal.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The open positions.</returns>
    Task<IReadOnlyList<Position>> GetOpenPositionsAsync(CancellationToken ct);
}

/// <summary>An executor that keeps no state of its own across restarts (such as the paper executor) and is told what it held.</summary>
public interface IRestorableExecutor
{
    /// <summary>Replaces what the executor believes is open and which orders it has already handled.</summary>
    /// <param name="positions">The open positions rebuilt from the journal.</param>
    /// <param name="knownOrders">The outcome of every order the journal shows as sent, so none is sent twice and a repeated id returns its original fill.</param>
    void Restore(IEnumerable<Position> positions, IEnumerable<OrderResult> knownOrders);
}
