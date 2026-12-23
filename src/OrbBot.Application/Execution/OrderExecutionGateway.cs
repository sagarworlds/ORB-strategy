using Microsoft.Extensions.Logging;
using OrbBot.Application.Live;
using OrbBot.Core.Domain;
using OrbBot.Core.Engines;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;

namespace OrbBot.Application.Execution;

/// <summary>
/// Turns each alerted signal into an order and each exit into a sale, simulated or real (spec section 8). Every order action
/// is journaled and alerted. The journal is the source of truth: an order is only sent if the journal has no record of its id,
/// so nothing is ordered twice. The bot only buys to open, and never sells more than it bought and the account still holds.
/// </summary>
public sealed class OrderExecutionGateway : IExecutionGateway
{
    private const int ExitAttempts = 3;
    private static readonly TimeSpan ExitRetryDelay = TimeSpan.FromSeconds(2);

    private readonly OrderSender _sender;
    private readonly BrokerAccount _account;
    private readonly IRestorableExecutor? _restorable;
    private readonly ContractResolver _contracts;
    private readonly ExecutionOptions _options;
    private readonly LiveOptions _live;
    private readonly JournalWriter _journal;
    private readonly AlertService _alerts;
    private readonly IStopProtection _protection;
    private readonly TradingMode _mode;
    private readonly ExitMode _exitMode;
    private readonly TimeProvider _clock;
    private readonly ILogger<OrderExecutionGateway> _logger;
    private readonly HashSet<string> _haltsTold = new(StringComparer.Ordinal);
    private bool _halted;

    /// <summary>Creates the gateway.</summary>
    /// <param name="sender">The journaled order sender.</param>
    /// <param name="account">What the executor says is held.</param>
    /// <param name="restorable">The executor, when it must be told after a restart what it held; null for a broker.</param>
    /// <param name="contracts">Finds lot and tick sizes.</param>
    /// <param name="options">Order settings.</param>
    /// <param name="live">Live settings (lots, timing).</param>
    /// <param name="journal">The journal writer.</param>
    /// <param name="alerts">The alert service.</param>
    /// <param name="protection">The broker-side stop, or <see cref="NoStopProtection"/>.</param>
    /// <param name="mode">Paper or live.</param>
    /// <param name="exitMode">The strategy's exit mode; Runners needs at least 2 lots.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="logger">Logger.</param>
    public OrderExecutionGateway(
        OrderSender sender,
        BrokerAccount account,
        IRestorableExecutor? restorable,
        ContractResolver contracts,
        ExecutionOptions options,
        LiveOptions live,
        JournalWriter journal,
        AlertService alerts,
        IStopProtection protection,
        TradingMode mode,
        ExitMode exitMode,
        TimeProvider clock,
        ILogger<OrderExecutionGateway> logger)
    {
        _sender = sender ?? throw new ArgumentNullException(nameof(sender));
        _account = account ?? throw new ArgumentNullException(nameof(account));
        _restorable = restorable;
        _contracts = contracts ?? throw new ArgumentNullException(nameof(contracts));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _live = live ?? throw new ArgumentNullException(nameof(live));
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        _alerts = alerts ?? throw new ArgumentNullException(nameof(alerts));
        _protection = protection ?? throw new ArgumentNullException(nameof(protection));
        _mode = mode ?? throw new ArgumentNullException(nameof(mode));
        _exitMode = exitMode;
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<int> SizeAsync(Signal signal, OptionPlan plan, DateOnly day, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(plan);
        string entryId = OrderJournal.ClientOrderId(day, signal, "BUY");

        if (_halted)
        {
            return await SkipAsync(day, entryId, "orders are halted until you have checked your positions and orders", ct).ConfigureAwait(false);
        }

        if (plan.Option is null || plan.Estimates is null)
        {
            return await SkipAsync(day, entryId, $"the option's price is unavailable ({plan.Unavailable})", ct).ConfigureAwait(false);
        }

        Contract? contract = await _contracts.ResolveAsync(plan.Option, ct).ConfigureAwait(false);
        if (contract is null)
        {
            return await SkipAsync(day, entryId, $"the lot size of {signal.Underlying.Code} options is unknown: the catalog cannot give it, so set Execution:LotSizes:{signal.Underlying.Code} (units per lot, from the exchange)", ct).ConfigureAwait(false);
        }

        SizingResult sizing = LotSizer.Size(_live.Lots, _options.MaxLossPerTradeRupees, _options.MaxDailyLossRupees, plan.Estimates.Delta, signal.R, contract.LotSize, _options.CostPerTradeRupees);
        if (sizing.Lots == 0)
        {
            return await SkipAsync(day, entryId, $"the estimated loss per lot at the stop is Rs {IndianNumber.Format(sizing.LossPerLot)} but your limit is Rs {IndianNumber.Format(sizing.CapRupees!.Value)}", ct).ConfigureAwait(false);
        }

        if (_exitMode == ExitMode.Runners && sizing.Lots < 2)
        {
            return await SkipAsync(day, entryId, "Runners mode needs at least 2 lots and your limit affords only 1", ct).ConfigureAwait(false);
        }

        return sizing.Lots;
    }

    /// <inheritdoc />
    public async Task EnterAsync(Signal signal, OptionPlan plan, int lots, DateOnly day, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(plan);
        string id = OrderJournal.ClientOrderId(day, signal, "BUY");

        // Already ordered (a restart, or a second call): find out what became of it, never order again.
        OrderEventPayload? known = (await _sender.OrdersAsync(day, ct).ConfigureAwait(false)).FirstOrDefault(o => o.ClientOrderId == id);
        if (known is not null)
        {
            await ReportEntryAsync(await _sender.RefreshAsync(known, day, ct).ConfigureAwait(false), day, ct).ConfigureAwait(false);
            return;
        }

        if (_halted)
        {
            return; // the halt has already been alerted, so the owner gets one warning rather than two
        }

        // SizeAsync decided against an order; say so now, after the signal alert has gone out.
        if (lots < 1 || await HasAsync($"order-skipped:{id}", ct).ConfigureAwait(false))
        {
            await AlertSkipAsync(day, id, ct).ConfigureAwait(false);
            return;
        }

        if (plan.Option is null || plan.Estimates is null)
        {
            await SkipAndAlertAsync(day, id, $"the option's price is unavailable ({plan.Unavailable})", ct).ConfigureAwait(false);
            return;
        }

        TimeSpan late = _clock.GetUtcNow() - signal.CompletedAt;
        if (late > _options.MaxEntryDelay)
        {
            await SkipAndAlertAsync(day, id, $"it is {late.TotalSeconds:0} s after the signal (the bot was restarted); an order now would not be the trade you were alerted about", ct).ConfigureAwait(false);
            return;
        }

        Contract? contract = await _contracts.ResolveAsync(plan.Option, ct).ConfigureAwait(false);
        if (contract is null)
        {
            await SkipAndAlertAsync(day, id, $"the lot size of {signal.Underlying.Code} options is unknown", ct).ConfigureAwait(false);
            return;
        }

        decimal limit = RoundUp(plan.Estimates.OptionLtp * (1 + (_options.EntryLimitBufferPercent / 100m)), contract.TickSize);
        var request = new OrderRequest(contract, OrderSide.Buy, lots, OrderType.Limit, limit, ProductType.Intraday, id, _options.EntryFillTimeout);

        // Written before the order so that a crash after the fill still leaves enough to place the protective stop.
        await _protection.RememberAsync(day, plan.Estimates.OptionLtp, plan.Estimates.Delta, ct).ConfigureAwait(false);

        OrderEventPayload payload = await _sender.SendAsync(request, day, ct).ConfigureAwait(false);
        await ReportEntryAsync(payload, day, ct).ConfigureAwait(false);
        if (payload.Status == OrderStatus.Filled)
        {
            await _protection.EnsureAsync(signal, signal.Levels.Stop, day, ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task ExitAsync(Signal signal, ExitFill fill, int fillIndex, bool tradeClosed, DateOnly day, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(fill);
        await SellAsync(signal, day, $"SELL{fillIndex}", tradeClosed ? null : fill.Lots, fill.Reason, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task FlattenAsync(Signal signal, ExitReason reason, DateOnly day, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(signal);
        return SellAsync(signal, day, "SELLX", null, reason, ct);
    }

    /// <inheritdoc />
    public async Task ProtectAsync(Signal signal, decimal stopLevel, DateOnly day, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(signal);
        if (await _protection.CheckAsync(day, ct).ConfigureAwait(false))
        {
            await RecordResultAsync(signal, day, ct).ConfigureAwait(false);
        }

        // An entry that had no answer may have one now; a filled one needs its protective stop straight away.
        foreach (OrderEventPayload unanswered in (await _sender.OrdersAsync(day, ct).ConfigureAwait(false)).Where(o => o.Side == OrderSide.Buy && o.Status == OrderStatus.Unknown))
        {
            OrderEventPayload now = await _sender.RefreshAsync(unanswered, day, ct).ConfigureAwait(false);
            if (now.Status != OrderStatus.Unknown)
            {
                await ReportEntryAsync(now, day, ct).ConfigureAwait(false);
            }
        }

        // While a sale of the bot's own is unanswered, a resting stop could sell the same lots a second time.
        IReadOnlyList<OrderEventPayload> orders = await _sender.OrdersAsync(day, ct).ConfigureAwait(false);
        if (!orders.Any(o => IsOwnSale(o) && o.Status is OrderStatus.Unknown or OrderStatus.Working))
        {
            await _protection.EnsureAsync(signal, stopLevel, day, ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task ReconcileAsync(DateOnly day, CancellationToken ct)
    {
        IReadOnlyList<OrderEventPayload> orders = await _sender.OrdersAsync(day, ct).ConfigureAwait(false);

        // A simulated executor forgets on restart. An order it never answered never happened, so it is not restored.
        _restorable?.Restore(OrderJournal.OpenPositions(orders), orders.Where(o => o.Status != OrderStatus.Unknown).Select(OrderJournal.ToResult));

        foreach (OrderEventPayload order in orders)
        {
            await _sender.RefreshAsync(order, day, ct).ConfigureAwait(false);
        }

        orders = await _sender.OrdersAsync(day, ct).ConfigureAwait(false);
        if (orders.Any(o => o.Status == OrderStatus.Unknown))
        {
            await HaltAsync(day, "the broker cannot say what became of an order (see your order book)", ct).ConfigureAwait(false);
            return;
        }

        IReadOnlyList<Position> expected = OrderJournal.OpenPositions(orders);
        IReadOnlyList<Position>? actual = await _account.PositionsAsync(ct).ConfigureAwait(false);
        if (actual is null)
        {
            await HaltAsync(day, "the open positions could not be read", ct).ConfigureAwait(false);
        }
        else if (!Agree(expected, actual))
        {
            await HaltAsync(day, $"the executor shows {actual.Count} open position(s) but the journal shows {expected.Count}", ct).ConfigureAwait(false);
        }
        else
        {
            _logger.LogInformation("The executor and the journal agree on {Count} open position(s) of the bot's", expected.Count);
        }
    }

    private bool Agree(IReadOnlyList<Position> expected, IReadOnlyList<Position> actual)
    {
        bool present = expected.All(e => actual.Where(a => a.Contract.Instrument == e.Contract.Instrument).Sum(a => a.Lots) is var lots
            && (_mode.StrictReconciliation ? lots == e.Lots : lots >= e.Lots));
        return present && (!_mode.StrictReconciliation || actual.Count == expected.Count);
    }

    private static bool IsOwnSale(OrderEventPayload order) => order.Side == OrderSide.Sell && order.TriggerPrice is null;

    private static int HeldLots(IReadOnlyList<OrderEventPayload> orders) => OrderJournal.OpenPositions(orders).Sum(p => p.Lots);

    /// <summary>
    /// Sells for one exit: <paramref name="wanted"/> lots, or everything when null. Each attempt has its own id, lots already
    /// sold for this exit are taken off, and nothing is sold while an earlier sale or the protective stop is unaccounted for.
    /// </summary>
    private async Task SellAsync(Signal signal, DateOnly day, string exit, int? wanted, ExitReason reason, CancellationToken ct)
    {
        string prefix = OrderJournal.ClientOrderId(day, signal, exit);
        bool IsThisExit(OrderEventPayload o) => o.ClientOrderId == prefix || o.ClientOrderId.StartsWith(prefix + "-R", StringComparison.Ordinal);

        IReadOnlyList<OrderEventPayload> orders = await _sender.OrdersAsync(day, ct).ConfigureAwait(false);
        foreach (OrderEventPayload unanswered in orders.Where(o => o.Status == OrderStatus.Unknown && o.TriggerPrice is null).ToArray())
        {
            await _sender.RefreshAsync(unanswered, day, ct).ConfigureAwait(false);
        }

        for (int pass = 0; pass < ExitAttempts; pass++)
        {
            // Already done (an exit replayed after a restart), or out of attempts: either way the protective stop is left alone
            // rather than cancelled for nothing.
            OrderEventPayload[] earlier = (await _sender.OrdersAsync(day, ct).ConfigureAwait(false)).Where(IsThisExit).ToArray();
            if (wanted is int all && earlier.Sum(o => o.FilledLots) >= all)
            {
                foreach (OrderEventPayload sold in earlier.Where(o => o.Status == OrderStatus.Filled))
                {
                    await ReportExitAsync(signal, reason, sold, day, ct).ConfigureAwait(false); // the crash may have eaten the message
                }

                return;
            }

            if (earlier.Length >= ExitAttempts)
            {
                return; // the owner has been told
            }

            bool released = await _protection.ReleaseAsync(day, ct).ConfigureAwait(false);
            orders = await _sender.OrdersAsync(day, ct).ConfigureAwait(false);
            int held = HeldLots(orders);
            if (held <= 0)
            {
                if (orders.Any(o => o.Side == OrderSide.Buy && o.Status == OrderStatus.Unknown))
                {
                    await WarnAsync(day, $"unconfirmed:{prefix}", $"{_mode.Tag} · the exit is due but the entry was never confirmed, so nothing is being sold; check your positions now", ct).ConfigureAwait(false);
                }

                await RecordResultAsync(signal, day, ct).ConfigureAwait(false);
                return; // nothing was bought (skipped or unfilled), or it is all sold already
            }

            OrderEventPayload[] mine = orders.Where(IsThisExit).ToArray();
            int lots = Math.Min(wanted is int w ? w - mine.Sum(o => o.FilledLots) : held, held);
            if (lots <= 0)
            {
                return;
            }

            if (orders.Any(o => IsOwnSale(o) && o.Status is OrderStatus.Unknown or OrderStatus.Working))
            {
                await HaltAsync(day, "a sale is unaccounted for, so nothing more will be sold (check your positions and order book now)", ct).ConfigureAwait(false);
                return;
            }

            OrderEventPayload entry = orders.First(o => o.Side == OrderSide.Buy && o.Status == OrderStatus.Filled);
            int? atBroker = released ? await _account.HeldLotsAsync(entry.Contract.Instrument, ct).ConfigureAwait(false) : null;
            string? blocked = !released ? "the protective stop could not be cancelled"
                : atBroker is null ? "the open positions could not be read"
                : atBroker <= 0 ? "the broker shows nothing to sell"
                : null;

            if (blocked is null)
            {
                string id = mine.Length == 0 ? prefix : $"{prefix}-R{mine.Length}";
                var request = new OrderRequest(entry.Contract, OrderSide.Sell, Math.Min(lots, atBroker!.Value), OrderType.Market, null, ProductType.Intraday, id, _options.EntryFillTimeout);
                OrderEventPayload sale = await _sender.SendAsync(request, day, ct).ConfigureAwait(false);

                if (sale.Status == OrderStatus.Filled)
                {
                    await ReportExitAsync(signal, reason, sale, day, ct).ConfigureAwait(false);
                    if (sale.FilledLots >= lots)
                    {
                        break;
                    }
                }
                else if (sale.Status is OrderStatus.Unknown or OrderStatus.Working)
                {
                    await HaltAsync(day, $"the sale of {OrderComposer.Label(sale.Contract.Instrument)} has no answer yet ({sale.Message})", ct).ConfigureAwait(false);
                    return;
                }
                else
                {
                    // Refused (usually no price at that moment). The id is spent, so a retry gets its own id.
                    await WarnAsync(day, $"order:{id}", OrderComposer.Refused(_mode.Tag, sale, OrderSide.Sell) + (pass + 1 < ExitAttempts ? "; trying again" : "; the position is still open"), ct).ConfigureAwait(false);
                }
            }
            else
            {
                await WarnAsync(day, $"blocked:{prefix}:{blocked}", $"{_mode.Tag} · not selling yet: {blocked}. Check your positions now", ct).ConfigureAwait(false);
            }

            if (pass + 1 < ExitAttempts)
            {
                await _clock.DelayAsync(ExitRetryDelay, ct).ConfigureAwait(false);
            }
        }

        // Whatever is still open after selling (a part-exit, or a sale that failed) goes back under the safety net.
        if (HeldLots(await _sender.OrdersAsync(day, ct).ConfigureAwait(false)) > 0 && wanted is null)
        {
            await _protection.EnsureAsync(signal, signal.Levels.Stop, day, ct).ConfigureAwait(false);
        }
    }

    private async Task ReportEntryAsync(OrderEventPayload order, DateOnly day, CancellationToken ct)
    {
        if (order.Side != OrderSide.Buy)
        {
            return;
        }

        if (order.Status is OrderStatus.Unknown or OrderStatus.Working)
        {
            await HaltAsync(day, $"the entry order for {OrderComposer.Label(order.Contract.Instrument)} has no answer yet ({order.Message})", ct).ConfigureAwait(false);
            return;
        }

        string text = order.Status switch
        {
            OrderStatus.Filled => OrderComposer.Entry(_mode.Tag, order),
            OrderStatus.Unfilled or OrderStatus.Cancelled => OrderComposer.NotFilled(_mode.Tag, order),
            _ => OrderComposer.Refused(_mode.Tag, order, OrderSide.Buy),
        };
        await _alerts.SendOnceAsync(day, $"order:{order.ClientOrderId}", new Notification(NotificationKind.Info, text), ct).ConfigureAwait(false);
    }

    private async Task ReportExitAsync(Signal signal, ExitReason reason, OrderEventPayload sale, DateOnly day, CancellationToken ct)
    {
        RupeeResult? result = await RecordResultAsync(signal, day, ct).ConfigureAwait(false);
        await _alerts.SendOnceAsync(day, $"order:{sale.ClientOrderId}", new Notification(NotificationKind.Exit, OrderComposer.Exit(_mode.Tag, sale, reason, result)), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Records the trade's rupee result once everything bought has been sold: what was sold for less what was paid, times the
    /// units, less costs. Returns null while part of the position is open or nothing was ever bought.
    /// </summary>
    private async Task<RupeeResult?> RecordResultAsync(Signal signal, DateOnly day, CancellationToken ct)
    {
        IReadOnlyList<OrderEventPayload> orders = await _sender.OrdersAsync(day, ct).ConfigureAwait(false);
        OrderEventPayload[] buys = orders.Where(o => o.Side == OrderSide.Buy && o.Status == OrderStatus.Filled).ToArray();
        OrderEventPayload[] sells = orders.Where(o => o.Side == OrderSide.Sell && o.Status == OrderStatus.Filled).ToArray();
        int bought = buys.Sum(o => o.FilledLots);
        int sold = sells.Sum(o => o.FilledLots);
        if (bought == 0 || sold < bought)
        {
            return null;
        }

        Contract contract = buys[0].Contract;
        decimal entry = buys.Sum(o => o.FillPrice!.Value * o.FilledLots) / bought;
        decimal exit = sells.Sum(o => o.FillPrice!.Value * o.FilledLots) / sold;
        decimal gross = (exit - entry) * sold * contract.LotSize;
        var result = new RupeeResult(
            signal.Underlying.Code, signal.Direction, OrderComposer.Label(contract.Instrument), bought, contract.LotSize,
            entry, exit, gross, _options.CostPerTradeRupees, gross - _options.CostPerTradeRupees);
        await _journal.WriteAsync(day, _mode.ClosedKind, $"{_mode.ClosedKind}:{day:yyyy-MM-dd}", $"{result.Option} {OrderComposer.Rupees(result.NetRupees)}", result, ct).ConfigureAwait(false);
        return result;
    }

    private async Task HaltAsync(DateOnly day, string reason, CancellationToken ct)
    {
        _halted = true;
        if (!_haltsTold.Add(reason))
        {
            return; // this is retried every few seconds; the owner is told once per run
        }

        string message = $"{_mode.Tag} · {reason}; no more orders will be placed until you check this";
        _logger.LogError("Orders halted: {Reason}", reason);
        await _journal.WriteAsync(day, JournalKind.Error, null, message, null, ct).ConfigureAwait(false);
        await _alerts.SendAsync(day, new Notification(NotificationKind.Warning, message), ct).ConfigureAwait(false);
    }

    private Task<bool> WarnAsync(DateOnly day, string key, string message, CancellationToken ct) =>
        _alerts.SendOnceAsync(day, key, new Notification(NotificationKind.Warning, message), ct);

    /// <summary>Writes down why no order will be placed. It is alerted later, so the signal alert always comes first.</summary>
    private async Task<int> SkipAsync(DateOnly day, string entryId, string reason, CancellationToken ct)
    {
        await RecordSkipAsync(day, entryId, reason, ct).ConfigureAwait(false);
        return 0;
    }

    private Task<bool> RecordSkipAsync(DateOnly day, string entryId, string reason, CancellationToken ct) =>
        _journal.WriteAsync(day, JournalKind.OrderEvent, $"order-skipped:{entryId}", OrderComposer.NoOrder(_mode.Tag, reason), null, ct);

    private async Task SkipAndAlertAsync(DateOnly day, string entryId, string reason, CancellationToken ct)
    {
        await RecordSkipAsync(day, entryId, reason, ct).ConfigureAwait(false);
        await AlertSkipAsync(day, entryId, ct).ConfigureAwait(false);
    }

    private async Task AlertSkipAsync(DateOnly day, string entryId, CancellationToken ct)
    {
        IReadOnlyList<JournalEntry> entries = await _journal.Journal.ReadDayAsync(day, ct).ConfigureAwait(false);
        JournalEntry? skip = entries.FirstOrDefault(e => e.Key == $"order-skipped:{entryId}");
        if (skip is not null)
        {
            await WarnAsync(day, $"order-skipped:{entryId}", skip.Summary, ct).ConfigureAwait(false);
        }
    }

    private Task<bool> HasAsync(string key, CancellationToken ct) => _journal.Journal.HasKeyAsync(key, ct);

    private static decimal RoundUp(decimal value, decimal tick) =>
        tick > 0 ? Math.Ceiling(value / tick) * tick : Math.Round(value, 2, MidpointRounding.ToPositiveInfinity);
}
