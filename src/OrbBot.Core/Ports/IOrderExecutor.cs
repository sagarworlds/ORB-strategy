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
    /// A stop-limit returns <see cref="OrderStatus.Working"/> once it is resting. An order that filled only in part is reported
    /// <see cref="OrderStatus.Filled"/> with the lots that did fill, after the rest is cancelled. When the executor cannot tell
    /// whether the broker has the order it returns <see cref="OrderStatus.Unknown"/> rather than throwing.
    /// </returns>
    Task<OrderResult> PlaceAsync(OrderRequest request, CancellationToken ct);

    /// <summary>Looks an order up by the id the bot gave it. Used to learn what happened before anything is sent again.</summary>
    /// <param name="clientOrderId">The bot's id.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>
    /// The order's current outcome; null only when the executor is certain it never received the id. When it cannot tell, it
    /// returns <see cref="OrderStatus.Unknown"/>.
    /// </returns>
    Task<OrderResult?> FindAsync(string clientOrderId, CancellationToken ct);

    /// <summary>Cancels an order that has not filled.</summary>
    /// <param name="brokerOrderId">The executor's id for the order.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>
    /// What became of the order; an order that already filled or does not exist is reported, not an error.
    /// <see cref="OrderStatus.Rejected"/> means there is no such order. While the order may still be resting the executor must
    /// answer <see cref="OrderStatus.Working"/> or <see cref="OrderStatus.Unknown"/>, because the caller sells on the strength
    /// of any other answer.
    /// </returns>
    Task<OrderResult> CancelAsync(string brokerOrderId, CancellationToken ct);

    /// <summary>Lists the positions currently open. Called on start, before any action, to reconcile with the journal.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The open positions.</returns>
    /// <exception cref="OrderExecutorException">The positions could not be read. An empty list is never used for that.</exception>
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
