using OrbBot.Application.Live;
using OrbBot.Core.Domain;
using OrbBot.Core.Engines;
using OrbBot.Core.Ports;

namespace OrbBot.Application.Execution;

/// <summary>The option price and delta at entry, kept in the journal so a restart estimates the same stop price.</summary>
/// <param name="OptionPrice">The option's price when the signal completed.</param>
/// <param name="Delta">The option delta.</param>
public sealed record ProtectionBasis(decimal OptionPrice, decimal Delta);

/// <summary>
/// The broker-side protective stop (spec section 8): a sell stop-limit on the option a buffer below its estimated price at the
/// index stop. It is only a safety net; the bot still exits on index levels, and always cancels this order first.
/// </summary>
public sealed class ProtectiveStop : IStopProtection
{
    private const int CancelAttempts = 3;
    private static readonly TimeSpan CancelRetryDelay = TimeSpan.FromSeconds(1);

    private readonly OrderSender _sender;
    private readonly BrokerAccount _account;
    private readonly ExecutionOptions _options;
    private readonly JournalWriter _journal;
    private readonly AlertService _alerts;
    private readonly TradingMode _mode;
    private readonly TimeProvider _clock;

    /// <summary>Creates the protective stop.</summary>
    /// <param name="sender">The journaled order sender.</param>
    /// <param name="account">What the broker says is held.</param>
    /// <param name="options">Order settings; both stop percentages must be set.</param>
    /// <param name="journal">The journal writer.</param>
    /// <param name="alerts">The alert service.</param>
    /// <param name="mode">The trading mode, for message prefixes.</param>
    /// <param name="clock">The clock.</param>
    /// <exception cref="ArgumentException">A stop percentage is not set.</exception>
    public ProtectiveStop(OrderSender sender, BrokerAccount account, ExecutionOptions options, JournalWriter journal, AlertService alerts, TradingMode mode, TimeProvider clock)
    {
        _sender = sender ?? throw new ArgumentNullException(nameof(sender));
        _account = account ?? throw new ArgumentNullException(nameof(account));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        _alerts = alerts ?? throw new ArgumentNullException(nameof(alerts));
        _mode = mode ?? throw new ArgumentNullException(nameof(mode));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));

        if (options.ProtectiveStopBufferPercent is null || options.ProtectiveStopLimitPercent is null)
        {
            throw new ArgumentException("Both protective stop percentages must be set.", nameof(options));
        }
    }

    /// <inheritdoc />
    public Task RememberAsync(DateOnly day, decimal optionPrice, decimal delta, CancellationToken ct) =>
        _journal.WriteAsync(day, JournalKind.ProtectionBasis, $"protect-basis:{day:yyyy-MM-dd}", $"option {optionPrice}, delta {delta}", new ProtectionBasis(optionPrice, delta), ct);

    /// <inheritdoc />
    public async Task EnsureAsync(Signal signal, decimal stopLevel, DateOnly day, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(signal);
        IReadOnlyList<OrderEventPayload> orders = await _sender.OrdersAsync(day, ct).ConfigureAwait(false);
        OrderEventPayload? entry = orders.FirstOrDefault(o => o.Side == OrderSide.Buy && o.Status == OrderStatus.Filled);
        int held = OrderJournal.OpenPositions(orders).Sum(p => p.Lots);
        if (entry is null || held <= 0)
        {
            return;
        }

        ProtectionBasis? basis = await BasisAsync(day, ct).ConfigureAwait(false);
        if (basis is null)
        {
            await WarnAsync(day, "nobasis", "no protective stop: the option price at entry is not in the journal", ct).ConfigureAwait(false);
            return;
        }

        decimal estimate = PremiumEstimator.EstimateAt(signal.Direction, basis.OptionPrice, basis.Delta, signal.EntryLevel, stopLevel);
        decimal tick = entry.Contract.TickSize;
        decimal trigger = RoundDown(estimate * (1 - (_options.ProtectiveStopBufferPercent!.Value / 100m)), tick);
        decimal limit = RoundDown(trigger * (1 - (_options.ProtectiveStopLimitPercent!.Value / 100m)), tick);
        if (trigger <= 0 || limit <= 0)
        {
            await WarnAsync(day, "noprice", "no protective stop: the estimated option price at the stop is too low to place one", ct).ConfigureAwait(false);
            return;
        }

        OrderEventPayload[] stops = orders.Where(o => o.TriggerPrice is not null).ToArray();
        foreach (OrderEventPayload unanswered in stops.Where(s => s.Status == OrderStatus.Unknown))
        {
            if ((await _sender.RefreshAsync(unanswered, day, ct).ConfigureAwait(false)).Status == OrderStatus.Unknown)
            {
                await WarnAsync(day, "unknown", "the broker cannot say whether the protective stop is resting; check your order book", ct).ConfigureAwait(false);
                return;
            }

            stops = (await _sender.OrdersAsync(day, ct).ConfigureAwait(false)).Where(o => o.TriggerPrice is not null).ToArray();
        }

        // Already resting as wanted, or already refused as wanted: asking again every few seconds would only repeat the refusal.
        if (stops.Any(s => s.Lots == held && s.TriggerPrice == trigger && s.Status is OrderStatus.Working or OrderStatus.Rejected))
        {
            return;
        }

        // A resting stop for the wrong size or level goes first: two resting sells could sell more than is held.
        if (!await ReleaseAsync(day, ct).ConfigureAwait(false) || OrderJournal.OpenPositions(await _sender.OrdersAsync(day, ct).ConfigureAwait(false)).Sum(p => p.Lots) != held)
        {
            return;
        }

        int? atBroker = await _account.HeldLotsAsync(entry.Contract.Instrument, ct).ConfigureAwait(false);
        if (atBroker is null || atBroker < held)
        {
            // A stop for more than the account holds would leave it short when it triggers.
            await WarnAsync(day, "mismatch", $"no protective stop: the broker does not show the {held} lot(s) the bot bought; check your positions", ct).ConfigureAwait(false);
            return;
        }

        var request = new OrderRequest(
            entry.Contract, OrderSide.Sell, held, OrderType.StopLimit, limit, ProductType.Intraday,
            OrderJournal.ClientOrderId(day, signal, $"STOP{stops.Length}"), _options.EntryFillTimeout, trigger);
        OrderEventPayload placed = await _sender.SendAsync(request, day, ct).ConfigureAwait(false);

        if (placed.Status == OrderStatus.Working)
        {
            await _alerts.SendOnceAsync(day, $"order:{placed.ClientOrderId}", new Notification(NotificationKind.Info, OrderComposer.StopPlaced(_mode.Tag, placed)), ct).ConfigureAwait(false);
        }
        else
        {
            await _alerts.SendOnceAsync(day, RefusedKey(placed), new Notification(NotificationKind.Warning, OrderComposer.StopFailed(_mode.Tag, placed)), ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<bool> ReleaseAsync(DateOnly day, CancellationToken ct)
    {
        foreach (OrderEventPayload stop in await RestingAsync(day, ct).ConfigureAwait(false))
        {
            OrderEventPayload now = stop.Status == OrderStatus.Unknown ? await _sender.RefreshAsync(stop, day, ct).ConfigureAwait(false) : stop;
            for (int attempt = 0; attempt < CancelAttempts && now.Status is OrderStatus.Working or OrderStatus.Unknown; attempt++)
            {
                if (attempt > 0)
                {
                    await _clock.DelayAsync(CancelRetryDelay, ct).ConfigureAwait(false);
                }

                now = await _sender.CancelAsync(now, day, ct).ConfigureAwait(false);
            }

            if (now.Status is OrderStatus.Working or OrderStatus.Unknown)
            {
                return false;
            }

            if (now.Status == OrderStatus.Filled)
            {
                await ReportSoldAsync(now, day, ct).ConfigureAwait(false);
            }
        }

        return true;
    }

    /// <inheritdoc />
    public async Task<bool> CheckAsync(DateOnly day, CancellationToken ct)
    {
        bool sold = false;
        IReadOnlyList<OrderEventPayload> orders = await _sender.OrdersAsync(day, ct).ConfigureAwait(false);
        foreach (OrderEventPayload stop in orders.Where(o => o.TriggerPrice is not null))
        {
            OrderEventPayload now = await _sender.RefreshAsync(stop, day, ct).ConfigureAwait(false);
            if (now.Status == OrderStatus.Filled)
            {
                // Also a stop found filled at start-up, after it triggered while the bot was down. Reporting is once only.
                await ReportSoldAsync(now, day, ct).ConfigureAwait(false);
                sold = true;
            }
            else if (now.Status == OrderStatus.Rejected)
            {
                await _alerts.SendOnceAsync(day, RefusedKey(now), new Notification(NotificationKind.Warning, OrderComposer.StopFailed(_mode.Tag, now)), ct).ConfigureAwait(false);
            }
            else if (now.Status == OrderStatus.Working
                && await _account.HeldLotsAsync(now.Contract.Instrument, ct).ConfigureAwait(false) is int lots
                && lots < now.Lots)
            {
                // The position was closed outside the bot (by the owner or the broker); the stop must not be left to sell again.
                await WarnAsync(day, "orphan", "the broker shows less than the protective stop would sell, so the stop is being cancelled; check your positions", ct).ConfigureAwait(false);
                await ReleaseAsync(day, ct).ConfigureAwait(false);
            }
        }

        return sold;
    }

    private async Task<IReadOnlyList<OrderEventPayload>> RestingAsync(DateOnly day, CancellationToken ct) =>
        (await _sender.OrdersAsync(day, ct).ConfigureAwait(false))
            .Where(o => o.TriggerPrice is not null && o.Status is OrderStatus.Working or OrderStatus.Unknown)
            .ToArray();

    private async Task<ProtectionBasis?> BasisAsync(DateOnly day, CancellationToken ct)
    {
        IReadOnlyList<JournalEntry> entries = await _journal.Journal.ReadDayAsync(day, ct).ConfigureAwait(false);
        JournalEntry? entry = entries.LastOrDefault(e => e.Kind == JournalKind.ProtectionBasis);
        return entry?.PayloadJson is null ? null : JournalJson.Deserialize<ProtectionBasis>(entry.PayloadJson);
    }

    private Task<bool> ReportSoldAsync(OrderEventPayload stop, DateOnly day, CancellationToken ct) =>
        _alerts.SendOnceAsync(day, $"stop-sold:{stop.ClientOrderId}", new Notification(NotificationKind.Exit, OrderComposer.StopSold(_mode.Tag, stop)), ct);

    private Task<bool> WarnAsync(DateOnly day, string what, string reason, CancellationToken ct) =>
        _alerts.SendOnceAsync(day, $"stop-{what}:{day:yyyy-MM-dd}", new Notification(NotificationKind.Warning, $"{_mode.Tag} · {reason}; the bot still manages the exit"), ct);

    // One key for "there is no stop", whether it was refused when placed or taken back later, so it is said once.
    private static string RefusedKey(OrderEventPayload stop) => $"stop-refused:{stop.ClientOrderId}";

    private static decimal RoundDown(decimal value, decimal tick) =>
        tick > 0 ? Math.Floor(value / tick) * tick : Math.Round(value, 2, MidpointRounding.ToNegativeInfinity);
}
