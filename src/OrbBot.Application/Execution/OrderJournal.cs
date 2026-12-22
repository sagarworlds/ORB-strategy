using OrbBot.Application.Live;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;

namespace OrbBot.Application.Execution;

/// <summary>One order action as the journal keeps it. Enough to rebuild the executor's view after a restart.</summary>
/// <param name="ClientOrderId">The id the bot gave the order.</param>
/// <param name="BrokerOrderId">The executor's id for it.</param>
/// <param name="Side">Buy or sell.</param>
/// <param name="Lots">Lots requested.</param>
/// <param name="Contract">The contract, with lot size.</param>
/// <param name="Status">What became of it; <see cref="OrderStatus.Unknown"/> from the moment before it is sent until an answer arrives.</param>
/// <param name="FillPrice">The fill price per unit, if filled.</param>
/// <param name="FilledLots">Lots filled.</param>
/// <param name="LimitPrice">The limit price, for a limit or stop-limit order.</param>
/// <param name="Message">The executor's note.</param>
/// <param name="TriggerPrice">The trigger price; set only for a protective stop.</param>
public sealed record OrderEventPayload(
    string ClientOrderId,
    string BrokerOrderId,
    OrderSide Side,
    int Lots,
    Contract Contract,
    OrderStatus Status,
    decimal? FillPrice,
    int FilledLots,
    decimal? LimitPrice,
    string Message,
    decimal? TriggerPrice = null);

/// <summary>The rupee result of a closed trade, simulated or real.</summary>
/// <param name="Underlying">The underlying code.</param>
/// <param name="Direction">The trade direction.</param>
/// <param name="Option">A label such as <c>NIFTY 25850 CE</c>.</param>
/// <param name="Lots">Lots traded.</param>
/// <param name="LotSize">Units per lot.</param>
/// <param name="EntryPrice">The average entry price per unit.</param>
/// <param name="ExitPrice">The average exit price per unit.</param>
/// <param name="GrossRupees">Price difference times units, before costs.</param>
/// <param name="CostRupees">Costs deducted.</param>
/// <param name="NetRupees">Gross minus costs.</param>
public sealed record RupeeResult(
    string Underlying,
    Direction Direction,
    string Option,
    int Lots,
    int LotSize,
    decimal EntryPrice,
    decimal ExitPrice,
    decimal GrossRupees,
    decimal CostRupees,
    decimal NetRupees);

/// <summary>Reads what the journal knows about orders, so the executor can be rebuilt and nothing is sent twice.</summary>
public static class OrderJournal
{
    /// <summary>Builds the stable id of an order from date, underlying and signal (spec section 8).</summary>
    /// <param name="day">The trading date.</param>
    /// <param name="signal">The signal.</param>
    /// <param name="suffix">Which order of the trade, such as <c>BUY</c> or <c>SELL0</c>.</param>
    /// <returns>For example <c>ORB-20261222-NIFTY-0940-BUY</c>.</returns>
    public static string ClientOrderId(DateOnly day, Signal signal, string suffix)
    {
        ArgumentNullException.ThrowIfNull(signal);
        return $"ORB-{day:yyyyMMdd}-{signal.Underlying.Code}-{Core.Time.Ist.TimeOf(signal.CompletedAt):HHmm}-{suffix}";
    }

    /// <summary>Reads a day's orders, one per id as last known, in the order they were first sent.</summary>
    /// <param name="entries">The day's journal entries.</param>
    /// <returns>The orders.</returns>
    public static IReadOnlyList<OrderEventPayload> OrdersOf(IEnumerable<JournalEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return entries
            .Where(e => e.Kind is JournalKind.OrderIntent or JournalKind.OrderEvent && e.PayloadJson is not null)
            .Select(e => JournalJson.Deserialize<OrderEventPayload>(e.PayloadJson!))
            .GroupBy(o => o.ClientOrderId, StringComparer.Ordinal)
            .Select(g => g.Last())
            .ToArray();
    }

    /// <summary>Works out what is open from the filled orders.</summary>
    /// <param name="orders">The day's orders.</param>
    /// <returns>The open positions: lots bought less lots sold, at the average buy price.</returns>
    public static IReadOnlyList<Position> OpenPositions(IEnumerable<OrderEventPayload> orders)
    {
        ArgumentNullException.ThrowIfNull(orders);
        var positions = new List<Position>();
        foreach (IGrouping<InstrumentRef, OrderEventPayload> group in orders.Where(o => o.Status == OrderStatus.Filled).GroupBy(o => o.Contract.Instrument))
        {
            OrderEventPayload[] buys = group.Where(o => o.Side == OrderSide.Buy).ToArray();
            int bought = buys.Sum(o => o.FilledLots);
            int sold = group.Where(o => o.Side == OrderSide.Sell).Sum(o => o.FilledLots);
            if (bought - sold > 0)
            {
                decimal average = buys.Sum(o => o.FillPrice!.Value * o.FilledLots) / bought;
                positions.Add(new Position(buys[0].Contract, bought - sold, average));
            }
        }

        return positions;
    }

    /// <summary>Turns a payload back into the outcome the executor gave.</summary>
    /// <param name="order">The payload.</param>
    /// <returns>The order result.</returns>
    public static OrderResult ToResult(OrderEventPayload order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return new OrderResult(order.ClientOrderId, order.BrokerOrderId, order.Status, order.FillPrice, order.FilledLots, order.Message);
    }
}
