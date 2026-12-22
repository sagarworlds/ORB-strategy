using OrbBot.Application.Live;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Throttling;

namespace OrbBot.Application.Execution;

/// <summary>
/// The only door to the executor. It writes an order down before sending it and writes the answer after, so whatever happens
/// in between (a crash, a dropped connection) an id that was ever written is never sent again; it is looked up instead.
/// </summary>
public sealed class OrderSender
{
    private readonly IOrderExecutor _executor;
    private readonly CallThrottle _rate;
    private readonly JournalWriter _journal;

    /// <summary>Creates the sender.</summary>
    /// <param name="executor">The paper or broker executor.</param>
    /// <param name="rate">Holds orders to the allowed rate (at most 10 a second).</param>
    /// <param name="journal">The journal writer.</param>
    public OrderSender(IOrderExecutor executor, CallThrottle rate, JournalWriter journal)
    {
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _rate = rate ?? throw new ArgumentNullException(nameof(rate));
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
    }

    /// <summary>Reads a day's orders from the journal.</summary>
    /// <param name="day">The trading date.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The orders, one per id.</returns>
    public async Task<IReadOnlyList<OrderEventPayload>> OrdersAsync(DateOnly day, CancellationToken ct) =>
        OrderJournal.OrdersOf(await _journal.Journal.ReadDayAsync(day, ct).ConfigureAwait(false));

    /// <summary>Sends an order, unless its id is already in the journal, in which case its current state is returned.</summary>
    /// <param name="request">The order.</param>
    /// <param name="day">The trading date.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The order as now known.</returns>
    public async Task<OrderEventPayload> SendAsync(OrderRequest request, DateOnly day, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        OrderEventPayload? known = (await OrdersAsync(day, ct).ConfigureAwait(false)).FirstOrDefault(o => o.ClientOrderId == request.ClientOrderId);
        if (known is not null)
        {
            return await RefreshAsync(known, day, ct).ConfigureAwait(false);
        }

        var intent = new OrderEventPayload(
            request.ClientOrderId, string.Empty, request.Side, request.Lots, request.Contract, OrderStatus.Unknown,
            null, 0, request.LimitPrice, "about to be sent", request.TriggerPrice);
        await _journal.WriteAsync(day, JournalKind.OrderIntent, $"order-intent:{request.ClientOrderId}", $"{intent.Side} {intent.Lots} to be sent", intent, ct).ConfigureAwait(false);

        await _rate.WaitAsync(ct).ConfigureAwait(false);
        OrderResult result = await _executor.PlaceAsync(request, ct).ConfigureAwait(false);

        OrderEventPayload answered = Apply(intent, result);
        await WriteAsync(day, $"order:{request.ClientOrderId}", answered, ct).ConfigureAwait(false);
        return answered;
    }

    /// <summary>Asks the executor what became of an order that was resting or unanswered, and records any change.</summary>
    /// <param name="order">The order as last known.</param>
    /// <param name="day">The trading date.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The order as now known.</returns>
    public async Task<OrderEventPayload> RefreshAsync(OrderEventPayload order, DateOnly day, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (order.Status is not (OrderStatus.Unknown or OrderStatus.Working))
        {
            return order;
        }

        OrderResult? found = await _executor.FindAsync(order.ClientOrderId, ct).ConfigureAwait(false);
        OrderResult now = found
            ?? new OrderResult(order.ClientOrderId, order.BrokerOrderId, OrderStatus.Rejected, null, 0, "The order never reached the broker.");
        return await ChangeAsync(order, now, day, ct).ConfigureAwait(false);
    }

    /// <summary>Cancels a resting order and records what became of it: it may turn out to have filled already.</summary>
    /// <param name="order">The order.</param>
    /// <param name="day">The trading date.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The order as now known.</returns>
    public async Task<OrderEventPayload> CancelAsync(OrderEventPayload order, DateOnly day, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (string.IsNullOrEmpty(order.BrokerOrderId))
        {
            // The broker never told us its id, so there is nothing to name in a cancel; all that can be done is to look it up.
            return await RefreshAsync(order, day, ct).ConfigureAwait(false);
        }

        await _rate.WaitAsync(ct).ConfigureAwait(false);
        OrderResult result = await _executor.CancelAsync(order.BrokerOrderId, ct).ConfigureAwait(false);
        return await ChangeAsync(order, result, day, ct).ConfigureAwait(false);
    }

    private static OrderEventPayload Apply(OrderEventPayload order, OrderResult result) => order with
    {
        BrokerOrderId = string.IsNullOrEmpty(result.BrokerOrderId) ? order.BrokerOrderId : result.BrokerOrderId,
        Status = result.Status,
        FillPrice = result.FillPrice,
        FilledLots = result.FilledLots,
        Message = result.Message,
    };

    private async Task<OrderEventPayload> ChangeAsync(OrderEventPayload order, OrderResult result, DateOnly day, CancellationToken ct)
    {
        OrderEventPayload changed = Apply(order, result);
        if (changed.Status != order.Status)
        {
            // No key: an order can go back to a state it was in before, and every change must be kept.
            await WriteAsync(day, null, changed, ct).ConfigureAwait(false);
        }

        return changed;
    }

    private Task<bool> WriteAsync(DateOnly day, string? key, OrderEventPayload order, CancellationToken ct) =>
        _journal.WriteAsync(day, JournalKind.OrderEvent, key, $"{order.Side} {order.Lots} {order.Status}", order, ct);
}
