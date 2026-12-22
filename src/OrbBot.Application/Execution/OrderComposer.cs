using OrbBot.Application.Live;
using OrbBot.Core.Domain;

namespace OrbBot.Application.Execution;

/// <summary>Composes the messages about simulated orders. Amounts are in rupees, written <c>Rs</c> so every console shows them.</summary>
public static class PaperComposer
{
    /// <summary>Formats an amount with its sign, such as <c>+Rs 2,630</c> or <c>−Rs 1,200</c> (a true minus sign).</summary>
    /// <param name="rupees">The amount.</param>
    /// <returns>The text.</returns>
    public static string Rupees(decimal rupees)
    {
        decimal rounded = Math.Round(rupees, 0, MidpointRounding.AwayFromZero);
        string number = IndianNumber.Format(Math.Abs(rounded));
        return rounded > 0 ? $"+Rs {number}" : rounded < 0 ? $"−Rs {number}" : "Rs 0";
    }

    /// <summary>Names an option, such as <c>NIFTY 25850 CE</c>.</summary>
    /// <param name="instrument">The option.</param>
    /// <returns>The label.</returns>
    public static string Label(InstrumentRef instrument)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        return $"{instrument.Underlying.Code} {instrument.Strike!.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} {(instrument.Right == OptionRight.Call ? "CE" : "PE")}";
    }

    /// <summary>The entry fill message.</summary>
    /// <param name="order">The filled order.</param>
    /// <returns>The text.</returns>
    public static string Entry(OrderEventPayload order)
    {
        ArgumentNullException.ThrowIfNull(order);
        int units = order.FilledLots * order.Contract.LotSize;
        return $"PAPER · bought {Lots(order.FilledLots)} ({units} units) {Label(order.Contract.Instrument)} @ {IndianNumber.Format(order.FillPrice!.Value, 2)}"
            + $"{(order.LimitPrice is { } limit ? $" (limit {IndianNumber.Format(limit, 2)})" : string.Empty)} · Rs {IndianNumber.Format(order.FillPrice.Value * units)} in";
    }

    /// <summary>The exit fill message, with the result when it closed the trade.</summary>
    /// <param name="order">The filled sell order.</param>
    /// <param name="reason">Why the engine exited.</param>
    /// <param name="result">The trade's result when this sale closed it; null for a part-exit.</param>
    /// <returns>The text.</returns>
    public static string Exit(OrderEventPayload order, ExitReason reason, PaperResult? result)
    {
        ArgumentNullException.ThrowIfNull(order);
        string sold = $"PAPER · sold {Lots(order.FilledLots)} {Label(order.Contract.Instrument)} @ {IndianNumber.Format(order.FillPrice!.Value, 2)} ({reason})";
        return result is null
            ? sold
            : $"{sold} · result {Rupees(result.NetRupees)} (gross {Rupees(result.GrossRupees)}, costs Rs {IndianNumber.Format(result.CostRupees)})";
    }

    /// <summary>The message when no order is placed for a signal.</summary>
    /// <param name="reason">Why.</param>
    /// <returns>The text.</returns>
    public static string NoOrder(string reason) => $"PAPER · no order for this signal: {reason}";

    /// <summary>The message when the entry did not fill.</summary>
    /// <param name="order">The unfilled order.</param>
    /// <returns>The text.</returns>
    public static string NotFilled(OrderEventPayload order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return $"PAPER · entry order for {Label(order.Contract.Instrument)} was not filled and was cancelled ({order.Message}); no paper position for this signal";
    }

    /// <summary>The message when an order is refused.</summary>
    /// <param name="order">The refused order.</param>
    /// <param name="side">Which side.</param>
    /// <returns>The text.</returns>
    public static string Refused(OrderEventPayload order, OrderSide side)
    {
        ArgumentNullException.ThrowIfNull(order);
        return $"PAPER · {(side == OrderSide.Buy ? "entry" : "exit")} order for {Label(order.Contract.Instrument)} was refused: {order.Message}";
    }

    private static string Lots(int lots) => lots == 1 ? "1 lot" : $"{lots} lots";

    /// <summary>The paper line of the daily summary.</summary>
    /// <param name="today">Today's paper trade, if any.</param>
    /// <param name="month">The month's paper trades, including today's.</param>
    /// <returns>The text.</returns>
    public static string SummaryLine(PaperResult? today, IReadOnlyList<PaperResult> month)
    {
        ArgumentNullException.ThrowIfNull(month);
        string day = today is null
            ? "no paper trade today"
            : $"{Rupees(today.NetRupees)} today ({today.Option}, {Lots(today.Lots)})";
        return $"Paper: {day} · month so far: {month.Count} {(month.Count == 1 ? "trade" : "trades")} · {Rupees(month.Sum(r => r.NetRupees))}";
    }
}
