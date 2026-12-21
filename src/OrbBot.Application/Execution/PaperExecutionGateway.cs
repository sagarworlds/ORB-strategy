using Microsoft.Extensions.Logging;
using OrbBot.Application.Live;
using OrbBot.Core.Domain;
using OrbBot.Core.Engines;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;
using OrbBot.Core.Throttling;
using OrbBot.Core.Time;

namespace OrbBot.Application.Execution;

/// <summary>
/// Paper trading: turns each alerted signal into simulated orders and each exit into a simulated sale (spec section 8). Every
/// order action is journaled and alerted. The journal is the source of truth: an order is only sent if the journal has no
/// record of its id, and after a restart the executor is rebuilt from the journal, so nothing is ordered twice.
/// </summary>
public sealed class PaperExecutionGateway : IExecutionGateway
{
    private const int ExitAttempts = 3;
    private static readonly TimeSpan ExitRetryDelay = TimeSpan.FromSeconds(2);

    private readonly IOrderExecutor _executor;
    private readonly IInstrumentCatalog? _catalog;
    private readonly ExecutionOptions _options;
    private readonly LiveOptions _live;
    private readonly JournalWriter _journal;
    private readonly AlertService _alerts;
    private readonly CallThrottle _orderRate;
    private readonly TimeProvider _clock;
    private readonly ILogger<PaperExecutionGateway> _logger;
    private readonly ExitMode _exitMode;
    private bool _halted;

    /// <summary>Creates the gateway.</summary>
    /// <param name="executor">The simulated executor.</param>
    /// <param name="catalog">The instrument catalog, for lot sizes; null when none is configured.</param>
    /// <param name="options">Order settings.</param>
    /// <param name="live">Live settings (lots, timing).</param>
    /// <param name="journal">The journal writer.</param>
    /// <param name="alerts">The alert service.</param>
    /// <param name="orderRate">Holds orders to the allowed rate (at most 10 a second).</param>
    /// <param name="exitMode">The strategy's exit mode; Runners needs at least 2 lots.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="logger">Logger.</param>
    public PaperExecutionGateway(IOrderExecutor executor, IInstrumentCatalog? catalog, ExecutionOptions options, LiveOptions live, JournalWriter journal, AlertService alerts, CallThrottle orderRate, ExitMode exitMode, TimeProvider clock, ILogger<PaperExecutionGateway> logger)
    {
        _exitMode = exitMode;
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _catalog = catalog;
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _live = live ?? throw new ArgumentNullException(nameof(live));
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        _alerts = alerts ?? throw new ArgumentNullException(nameof(alerts));
        _orderRate = orderRate ?? throw new ArgumentNullException(nameof(orderRate));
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
            return await SkipAsync(day, entryId, "orders are halted because the executor and the journal disagreed about open positions", ct).ConfigureAwait(false);
        }

        if (plan.Option is null || plan.Estimates is null)
        {
            return await SkipAsync(day, entryId, $"the option's price is unavailable ({plan.Unavailable})", ct).ConfigureAwait(false);
        }

        Contract? contract = await ResolveContractAsync(plan.Option, ct).ConfigureAwait(false);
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

        // Already ordered: a restart, or a second call, must not order again.
        if (await HasAsync($"order:{id}", ct).ConfigureAwait(false) || _halted)
        {
            return;
        }

        // SizeAsync decided against an order; say so now, after the signal alert has gone out.
        if (lots < 1 || await HasAsync($"order-skipped:{id}", ct).ConfigureAwait(false))
        {
            await AlertSkipAsync(day, id, ct).ConfigureAwait(false);
            return;
        }

        if (plan.Option is null || plan.Estimates is null)
        {
            await RecordSkipAsync(day, id, $"the option's price is unavailable ({plan.Unavailable})", ct).ConfigureAwait(false);
            await AlertSkipAsync(day, id, ct).ConfigureAwait(false);
            return;
        }

        TimeSpan late = _clock.GetUtcNow() - signal.CompletedAt;
        if (late > _options.MaxEntryDelay)
        {
            await RecordSkipAsync(day, id, $"it is {late.TotalSeconds:0} s after the signal (the bot was restarted); an order now would not be the trade you were alerted about", ct).ConfigureAwait(false);
            await AlertSkipAsync(day, id, ct).ConfigureAwait(false);
            return;
        }

        Contract? contract = await ResolveContractAsync(plan.Option, ct).ConfigureAwait(false);
        if (contract is null)
        {
            await RecordSkipAsync(day, id, $"the lot size of {signal.Underlying.Code} options is unknown", ct).ConfigureAwait(false);
            await AlertSkipAsync(day, id, ct).ConfigureAwait(false);
            return;
        }

        decimal limit = RoundUp(plan.Estimates.OptionLtp * (1 + (_options.EntryLimitBufferPercent / 100m)), contract.TickSize);
        var request = new OrderRequest(contract, OrderSide.Buy, lots, OrderType.Limit, limit, ProductType.Intraday, id, _options.EntryFillTimeout);

        OrderEventPayload payload = await PlaceAndRecordAsync(request, day, ct).ConfigureAwait(false);
        string text = payload.Status switch
        {
            OrderStatus.Filled => PaperComposer.Entry(payload),
            OrderStatus.Unfilled => PaperComposer.NotFilled(payload),
            _ => PaperComposer.Refused(payload, OrderSide.Buy),
        };
        await _alerts.SendOnceAsync(day, $"order:{id}", new Notification(NotificationKind.Info, text), ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ExitAsync(Signal signal, ExitFill fill, int fillIndex, bool tradeClosed, DateOnly day, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(fill);

        IReadOnlyList<OrderEventPayload> orders = OrderJournal.OrdersOf(await _journal.Journal.ReadDayAsync(day, ct).ConfigureAwait(false));
        OrderEventPayload? entry = orders.FirstOrDefault(o => o.Side == OrderSide.Buy && o.Status == OrderStatus.Filled);
        if (entry is null)
        {
            return; // there is no paper position for this trade (sizing skipped it, or the entry did not fill)
        }

        int held = entry.FilledLots - orders.Where(o => o.Side == OrderSide.Sell && o.Status == OrderStatus.Filled).Sum(o => o.FilledLots);
        if (held <= 0)
        {
            return;
        }

        int lots = tradeClosed ? held : Math.Min(fill.Lots, held);
        for (int attempt = 0; attempt < ExitAttempts; attempt++)
        {
            string id = OrderJournal.ClientOrderId(day, signal, attempt == 0 ? $"SELL{fillIndex}" : $"SELL{fillIndex}-R{attempt}");
            if (await HasAsync($"order:{id}", ct).ConfigureAwait(false))
            {
                return; // this exit was already ordered (a restart replaying it)
            }

            var request = new OrderRequest(entry.Contract, OrderSide.Sell, lots, OrderType.Market, null, ProductType.Intraday, id, _options.EntryFillTimeout);
            OrderEventPayload payload = await PlaceAndRecordAsync(request, day, ct).ConfigureAwait(false);

            if (payload.Status == OrderStatus.Filled)
            {
                await ReportExitAsync(signal, fill, payload, tradeClosed && lots == held, day, id, ct).ConfigureAwait(false);
                return;
            }

            // Refused (usually no price at that moment). The id is spent, so a retry gets its own id.
            await _alerts.SendOnceAsync(day, $"order:{id}", new Notification(NotificationKind.Warning, PaperComposer.Refused(payload, OrderSide.Sell) + (attempt + 1 < ExitAttempts ? "; trying again" : "; the paper position is still open")), ct).ConfigureAwait(false);
            await _clock.DelayAsync(ExitRetryDelay, ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task ReconcileAsync(DateOnly day, CancellationToken ct)
    {
        IReadOnlyList<OrderEventPayload> orders = OrderJournal.OrdersOf(await _journal.Journal.ReadDayAsync(day, ct).ConfigureAwait(false));
        IReadOnlyList<Position> expected = OrderJournal.OpenPositions(orders);

        if (_executor is IRestorableExecutor restorable)
        {
            restorable.Restore(expected, orders.Select(OrderJournal.ToResult));
        }

        IReadOnlyList<Position> actual = await _executor.GetOpenPositionsAsync(ct).ConfigureAwait(false);
        bool agree = expected.Count == actual.Count
            && expected.All(e => actual.Any(a => a.Contract.Instrument == e.Contract.Instrument && a.Lots == e.Lots));
        if (agree)
        {
            _logger.LogInformation("The executor and the journal agree: {Count} open position(s)", actual.Count);
            return;
        }

        _halted = true;
        string message = $"PAPER · the executor shows {actual.Count} open position(s) but the journal shows {expected.Count}; no more orders will be placed until you check this";
        await _journal.WriteAsync(day, JournalKind.Error, null, message, null, ct).ConfigureAwait(false);
        await _alerts.SendAsync(day, new Notification(NotificationKind.Warning, message), ct).ConfigureAwait(false);
    }

    private async Task<OrderEventPayload> PlaceAndRecordAsync(OrderRequest request, DateOnly day, CancellationToken ct)
    {
        await _orderRate.WaitAsync(ct).ConfigureAwait(false);
        OrderResult result = await _executor.PlaceAsync(request, ct).ConfigureAwait(false);

        var payload = new OrderEventPayload(
            request.ClientOrderId,
            result.BrokerOrderId,
            request.Side,
            request.Lots,
            request.Contract,
            result.Status,
            result.FillPrice,
            result.FilledLots,
            request.LimitPrice,
            result.Message);
        await _journal.WriteAsync(day, JournalKind.OrderEvent, $"order:{request.ClientOrderId}", $"{request.Side} {request.Lots} {result.Status}", payload, ct).ConfigureAwait(false);
        return payload;
    }

    private async Task ReportExitAsync(Signal signal, ExitFill fill, OrderEventPayload sale, bool closed, DateOnly day, string id, CancellationToken ct)
    {
        PaperResult? result = null;
        if (closed)
        {
            IReadOnlyList<OrderEventPayload> orders = OrderJournal.OrdersOf(await _journal.Journal.ReadDayAsync(day, ct).ConfigureAwait(false));
            result = ResultOf(signal, orders);
            await _journal.WriteAsync(day, JournalKind.PaperTradeClosed, $"papertrade:{day:yyyy-MM-dd}", $"{result.Option} {PaperComposer.Rupees(result.NetRupees)}", result, ct).ConfigureAwait(false);
        }

        await _alerts.SendOnceAsync(day, $"order:{id}", new Notification(NotificationKind.Exit, PaperComposer.Exit(sale, fill.Reason, result)), ct).ConfigureAwait(false);
    }

    /// <summary>The rupee result of a trade from its real simulated fills: what was sold for less what was paid, times the units, less costs.</summary>
    private PaperResult ResultOf(Signal signal, IReadOnlyList<OrderEventPayload> orders)
    {
        OrderEventPayload[] buys = orders.Where(o => o.Side == OrderSide.Buy && o.Status == OrderStatus.Filled).ToArray();
        OrderEventPayload[] sells = orders.Where(o => o.Side == OrderSide.Sell && o.Status == OrderStatus.Filled).ToArray();
        Contract contract = buys[0].Contract;
        int bought = buys.Sum(o => o.FilledLots);
        int sold = sells.Sum(o => o.FilledLots);
        decimal entry = buys.Sum(o => o.FillPrice!.Value * o.FilledLots) / bought;
        decimal exit = sells.Sum(o => o.FillPrice!.Value * o.FilledLots) / sold;
        decimal gross = (exit - entry) * sold * contract.LotSize;
        return new PaperResult(
            signal.Underlying.Code, signal.Direction, PaperComposer.Label(contract.Instrument), bought, contract.LotSize,
            entry, exit, gross, _options.CostPerTradeRupees, gross - _options.CostPerTradeRupees);
    }

    private async Task<Contract?> ResolveContractAsync(InstrumentRef option, CancellationToken ct)
    {
        // The catalog wins. Only if it cannot say do the owner's own lot sizes apply.
        if (_catalog is not null)
        {
            try
            {
                return await _catalog.GetContractAsync(option, ct).ConfigureAwait(false);
            }
            catch (MarketDataException ex)
            {
                _logger.LogInformation("The catalog has no contract terms ({Reason}); trying Execution:LotSizes", ex.Message);
            }
        }

        return _options.LotSizes.TryGetValue(option.Underlying.Code, out int lot) && lot >= 1
            ? new Contract(option, lot, _options.OptionTickSize)
            : null;
    }

    /// <summary>Writes down why no order will be placed. It is alerted later, so the signal alert always comes first.</summary>
    private async Task<int> SkipAsync(DateOnly day, string entryId, string reason, CancellationToken ct)
    {
        await RecordSkipAsync(day, entryId, reason, ct).ConfigureAwait(false);
        return 0;
    }

    private Task<bool> RecordSkipAsync(DateOnly day, string entryId, string reason, CancellationToken ct) =>
        _journal.WriteAsync(day, JournalKind.OrderEvent, $"order-skipped:{entryId}", PaperComposer.NoOrder(reason), null, ct);

    private async Task AlertSkipAsync(DateOnly day, string entryId, CancellationToken ct)
    {
        IReadOnlyList<JournalEntry> entries = await _journal.Journal.ReadDayAsync(day, ct).ConfigureAwait(false);
        JournalEntry? skip = entries.FirstOrDefault(e => e.Key == $"order-skipped:{entryId}");
        if (skip is not null)
        {
            await _alerts.SendOnceAsync(day, $"order-skipped:{entryId}", new Notification(NotificationKind.Warning, skip.Summary), ct).ConfigureAwait(false);
        }
    }

    private Task<bool> HasAsync(string key, CancellationToken ct) => _journal.Journal.HasKeyAsync(key, ct);

    private static decimal RoundUp(decimal value, decimal tick) =>
        tick > 0 ? Math.Ceiling(value / tick) * tick : Math.Round(value, 2, MidpointRounding.ToPositiveInfinity);
}
