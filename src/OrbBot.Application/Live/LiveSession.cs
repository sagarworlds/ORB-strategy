using System.Globalization;
using Microsoft.Extensions.Logging;
using OrbBot.Application.Execution;
using OrbBot.Core.Domain;
using OrbBot.Core.Engines;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;
using OrbBot.Core.Time;

namespace OrbBot.Application.Live;

/// <summary>
/// Runs one trading day live (spec section 5.1): login check, opening range, a check at every 5-minute close, the trade
/// monitor, "no trade today", the time exit and the daily summary. All decisions come from the same pure engines the
/// backtester uses; this class only supplies timing, data, alerts and the journal. A restart rebuilds the day from the
/// journal and the day's candles and never alerts or enters twice.
/// </summary>
public sealed class LiveSession
{
    private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FifteenMinutes = TimeSpan.FromMinutes(15);

    private readonly OrbSettings _settings;
    private readonly LiveOptions _options;
    private readonly DayEngine _dayEngine;
    private readonly ITradingCalendar _calendar;
    private readonly CandleFetcher _fetcher;
    private readonly SessionGate _gate;
    private readonly OptionPlanner _planner;
    private readonly TradeMonitor _monitor;
    private readonly AlertService _alerts;
    private readonly JournalWriter _journal;
    private readonly IKillSwitch _kill;
    private readonly IExecutionGateway _gateway;
    private readonly PerformanceReader _performance;
    private readonly WeeklySummaryService _weekly;
    private readonly SessionSnapshot _snapshot;
    private readonly TimeProvider _clock;
    private readonly ILogger<LiveSession> _logger;

    /// <summary>Creates the session. It is wired by dependency injection; each collaborator has one job.</summary>
    /// <param name="settings">Validated strategy settings.</param>
    /// <param name="options">Live timing settings.</param>
    /// <param name="dayEngine">The day engine.</param>
    /// <param name="calendar">The trading calendar.</param>
    /// <param name="fetcher">Candle fetching with the timing rules.</param>
    /// <param name="gate">The broker login gate.</param>
    /// <param name="planner">Option selection and pricing.</param>
    /// <param name="monitor">The trade monitor.</param>
    /// <param name="alerts">Message delivery.</param>
    /// <param name="journal">The journal writer.</param>
    /// <param name="kill">The kill switch.</param>
    /// <param name="gateway">Order handling: nothing in alerts-only mode, simulated orders in paper mode.</param>
    /// <param name="performance">Reads past results for the summaries.</param>
    /// <param name="weekly">Sends the weekly summary on the week's last trading day.</param>
    /// <param name="snapshot">Where the status snapshot is published.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="logger">Logger.</param>
    public LiveSession(
        OrbSettings settings,
        LiveOptions options,
        DayEngine dayEngine,
        ITradingCalendar calendar,
        CandleFetcher fetcher,
        SessionGate gate,
        OptionPlanner planner,
        TradeMonitor monitor,
        AlertService alerts,
        JournalWriter journal,
        IKillSwitch kill,
        IExecutionGateway gateway,
        PerformanceReader performance,
        WeeklySummaryService weekly,
        SessionSnapshot snapshot,
        TimeProvider clock,
        ILogger<LiveSession> logger)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _dayEngine = dayEngine ?? throw new ArgumentNullException(nameof(dayEngine));
        _calendar = calendar ?? throw new ArgumentNullException(nameof(calendar));
        _fetcher = fetcher ?? throw new ArgumentNullException(nameof(fetcher));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _planner = planner ?? throw new ArgumentNullException(nameof(planner));
        _monitor = monitor ?? throw new ArgumentNullException(nameof(monitor));
        _alerts = alerts ?? throw new ArgumentNullException(nameof(alerts));
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        _kill = kill ?? throw new ArgumentNullException(nameof(kill));
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _performance = performance ?? throw new ArgumentNullException(nameof(performance));
        _weekly = weekly ?? throw new ArgumentNullException(nameof(weekly));
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Runs the day from now until the summary has been sent.</summary>
    /// <param name="date">The IST trading date.</param>
    /// <param name="ct">Cancellation, for shutdown.</param>
    /// <returns>A task that completes when the day is done. On a weekend, holiday or special session it completes at once, silently.</returns>
    /// <exception cref="JournalException">The journal could not be written; the bot cannot promise "no duplicate alerts" without it.</exception>
    public async Task RunDayAsync(DateOnly date, CancellationToken ct)
    {
        DayState initial = _dayEngine.StartDay(date, _calendar);
        if (initial.Status == DayStatus.NotTradingDay)
        {
            await _journal.WriteAsync(date, JournalKind.NotTradingDay, $"day-not-trading:{D(date)}", "Not a trading day; nothing to do", null, ct).ConfigureAwait(false);
            return;
        }

        var ctx = new DayContext(date, initial, Ist.At(date, _settings.RangeEnd), Ist.At(date, _settings.EntryCutoff));
        await _journal.WriteAsync(date, JournalKind.DayStarted, $"day-started:{D(date)}", "Day started", null, ct).ConfigureAwait(false);
        Publish(ctx);

        await _alerts.SendOnceAsync(
            date,
            $"startup:{D(date)}",
            new Notification(NotificationKind.Startup, AlertComposer.Startup(date, _options.DataProviderName, _options.OrdersLabel, initial.Order.Select(u => u.Code))),
            ct).ConfigureAwait(false);

        if (await _gate.EnsureReadyAsync(date, ctx.Cutoff, ct).ConfigureAwait(false))
        {
            ctx.ReadyAt = _clock.GetUtcNow();
            // Orders first: the executor must agree with the journal before anything can be re-entered or re-exited.
            await _gateway.ReconcileAsync(date, ct).ConfigureAwait(false);
            await RecoverAsync(ctx, ct).ConfigureAwait(false);
            await EvaluateAsync(ctx, ct).ConfigureAwait(false);
        }
        else
        {
            ctx.Abandoned = true;
        }

        await FinishAsync(ctx, ct).ConfigureAwait(false);
    }

    private async Task EvaluateAsync(DayContext ctx, CancellationToken ct)
    {
        while (!ctx.Abandoned && ctx.State.Status == DayStatus.Watching && ctx.NextBoundary <= ctx.Cutoff)
        {
            DateTimeOffset boundary = ctx.NextBoundary;
            await _clock.DelayUntilAsync(boundary + _options.CandleCloseBuffer, ct).ConfigureAwait(false);

            if (await KillSwitchHoldsAsync(ctx, boundary, ct).ConfigureAwait(false))
            {
                continue;
            }

            await EvaluateBoundaryAsync(ctx, boundary, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Applies the kill switch. Returns true when this boundary must not be evaluated.</summary>
    private async Task<bool> KillSwitchHoldsAsync(DayContext ctx, DateTimeOffset boundary, CancellationToken ct)
    {
        bool triggered = _kill.IsTriggered;
        if (triggered && !ctx.Halted)
        {
            ctx.Halted = true;
            await _journal.WriteAsync(ctx.Date, JournalKind.KillSwitch, null, "Kill switch on: no new entries", null, ct).ConfigureAwait(false);
            await _alerts.SendAsync(ctx.Date, new Notification(NotificationKind.Warning, "Kill switch on: no new entries today until /resume"), ct).ConfigureAwait(false);
        }
        else if (!triggered && ctx.Halted)
        {
            // Resuming: catch up on what closed meanwhile. A signal that completed while entries were off counts as
            // missed, because the bot was not ready to take it.
            ctx.Halted = false;
            ctx.ReadyAt = _clock.GetUtcNow();
            await _journal.WriteAsync(ctx.Date, JournalKind.KillSwitch, null, "Kill switch off: watching again", null, ct).ConfigureAwait(false);
            await _alerts.SendAsync(ctx.Date, new Notification(NotificationKind.Info, "Kill switch off: watching again"), ct).ConfigureAwait(false);
            await RecoverAsync(ctx, ct).ConfigureAwait(false);
            return true;
        }

        if (ctx.Halted)
        {
            ctx.NextBoundary = boundary + FiveMinutes;
            Publish(ctx);
        }

        return ctx.Halted;
    }

    private async Task EvaluateBoundaryAsync(DayContext ctx, DateTimeOffset boundary, CancellationToken ct)
    {
        var candles = new List<Candle>();
        foreach (Underlying underlying in ctx.State.Order)
        {
            foreach ((CandleInterval interval, TimeSpan length) in CandlesDueAt(ctx, boundary))
            {
                CandleFetch fetch = await _fetcher.FetchAsync(underlying, interval, boundary - length, ctx.Date, ct).ConfigureAwait(false);
                switch (fetch.Outcome)
                {
                    case FetchOutcome.Found:
                        candles.Add(fetch.Candle!);
                        break;

                    case FetchOutcome.Late:
                        await ReportLateAsync(ctx, underlying, interval, boundary, ct).ConfigureAwait(false);
                        break;

                    case FetchOutcome.LoginRequired:
                        await ReloginAsync(ctx, ct).ConfigureAwait(false);
                        return;
                }
            }
        }

        DayStep step = _dayEngine.OnCandlesClosed(ctx.State, candles);
        ctx.State = step.State;
        ctx.NextBoundary = boundary + FiveMinutes;
        await HandleEventsAsync(ctx, step.Events, ct).ConfigureAwait(false);
        Publish(ctx);
    }

    /// <summary>The 5-minute candle closes at every boundary after the range; the 15-minute candle at every third one, starting with the range candle.</summary>
    private static IEnumerable<(CandleInterval Interval, TimeSpan Length)> CandlesDueAt(DayContext ctx, DateTimeOffset boundary)
    {
        if (boundary > ctx.RangeEnd)
        {
            yield return (CandleInterval.FiveMinutes, FiveMinutes);
        }

        if ((boundary - ctx.RangeEnd).Ticks % FifteenMinutes.Ticks == 0)
        {
            yield return (CandleInterval.FifteenMinutes, FifteenMinutes);
        }
    }

    private async Task ReportLateAsync(DayContext ctx, Underlying underlying, CandleInterval interval, DateTimeOffset boundary, CancellationToken ct)
    {
        string key = $"late:{D(ctx.Date)}:{underlying.Code}:{interval}:{Ist.TimeOf(boundary):HH:mm}";
        string text = AlertComposer.CandleLate(underlying, boundary);
        bool first = await _journal.WriteAsync(ctx.Date, JournalKind.CandleLate, key, text, null, ct).ConfigureAwait(false);
        if (first)
        {
            await _alerts.SendAsync(ctx.Date, new Notification(NotificationKind.Warning, text), ct).ConfigureAwait(false);
        }
    }

    private async Task ReloginAsync(DayContext ctx, CancellationToken ct)
    {
        if (!await _gate.EnsureReadyAsync(ctx.Date, ctx.Cutoff, ct).ConfigureAwait(false))
        {
            ctx.Abandoned = true;
            return;
        }

        ctx.ReadyAt = _clock.GetUtcNow();
        await RecoverAsync(ctx, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Rebuilds the day: restores an open trade from the journal, then replays every candle that closed more than one buffer
    /// ago through a fresh engine. Alerts are keyed, so nothing already sent is sent again. A signal found here that
    /// completed before the bot was ready is a missed signal (spec section 5.3).
    /// </summary>
    private async Task RecoverAsync(DayContext ctx, CancellationToken ct)
    {
        await RestoreTradeAsync(ctx, ct).ConfigureAwait(false);

        DateTimeOffset now = _clock.GetUtcNow();
        DateTimeOffset catchUpTo = FloorToFiveMinutes(now - _options.CandleCloseBuffer);
        if (catchUpTo < ctx.RangeEnd)
        {
            ctx.NextBoundary = ctx.RangeEnd;
            Publish(ctx);
            return;
        }

        List<Candle>? candles = await FetchHistoryAsync(ctx, catchUpTo, ct).ConfigureAwait(false);
        if (candles is null)
        {
            ctx.Abandoned = true;
            return;
        }

        DayState fresh = _dayEngine.StartDay(ctx.Date, _calendar);
        DayStep step = _dayEngine.OnCandlesClosed(fresh, candles);
        ctx.State = ctx.Trade is { } restored
            ? step.State with { Status = restored.IsOpen ? DayStatus.TradeOpen : DayStatus.Completed }
            : step.State;
        ctx.NextBoundary = catchUpTo + FiveMinutes;

        await HandleEventsAsync(ctx, step.Events, ct).ConfigureAwait(false);
        Publish(ctx);
    }

    private async Task<List<Candle>?> FetchHistoryAsync(DayContext ctx, DateTimeOffset catchUpTo, CancellationToken ct)
    {
        while (true)
        {
            try
            {
                var all = new List<Candle>();
                foreach (Underlying underlying in ctx.State.Order)
                {
                    all.AddRange(await _fetcher.FetchSinceOpenAsync(underlying, ctx.Date, catchUpTo, ct).ConfigureAwait(false));
                }

                return all;
            }
            catch (MarketDataException ex) when (ex.Failure == MarketDataFailure.LoginRequired)
            {
                if (!await _gate.EnsureReadyAsync(ctx.Date, ctx.Cutoff, ct).ConfigureAwait(false))
                {
                    return null;
                }

                ctx.ReadyAt = _clock.GetUtcNow();
            }
            catch (MarketDataException ex)
            {
                _logger.LogWarning(ex, "Catching up on today's candles failed ({Failure})", ex.Failure);
                await _alerts.SendAsync(ctx.Date, new Notification(NotificationKind.Warning, $"Could not read today's candles yet ({ex.Message}) · still trying"), ct).ConfigureAwait(false);
                if (_clock.GetUtcNow() >= ctx.Cutoff)
                {
                    return null;
                }

                await _clock.DelayAsync(_options.CandleRetryInterval, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task RestoreTradeAsync(DayContext ctx, CancellationToken ct)
    {
        if (ctx.Trade is not null)
        {
            return;
        }

        IReadOnlyList<JournalEntry> entries = await _journal.Journal.ReadDayAsync(ctx.Date, ct).ConfigureAwait(false);
        JournalEntry? opened = entries.LastOrDefault(e => e.Kind == JournalKind.TradeOpened);
        if (opened?.PayloadJson is null)
        {
            return;
        }

        TradeOpenedPayload payload = JournalJson.Deserialize<TradeOpenedPayload>(opened.PayloadJson);
        TradeState trade = TradeState.Open(payload.Signal, payload.Lots, payload.Mode);
        foreach (JournalEntry entry in entries.SkipWhile(e => e != opened).Skip(1))
        {
            switch (entry.Kind)
            {
                case JournalKind.ExitRecorded when entry.PayloadJson is not null:
                    trade = trade.WithFill(JournalJson.Deserialize<ExitRecordedPayload>(entry.PayloadJson).Fill);
                    break;
                case JournalKind.StopMoved when entry.PayloadJson is not null:
                    StopMovedPayload moved = JournalJson.Deserialize<StopMovedPayload>(entry.PayloadJson);
                    trade = trade.WithStop(moved.To, t1Reached: true, t2Reached: moved.Trigger == ExitReason.T2);
                    break;
            }
        }

        ctx.Trade = trade;
        ctx.Plan = await _planner.PlanAsync(payload.Signal, ctx.Date, ct).ConfigureAwait(false);

        // If the crash came before the alert went out, it goes out now; if it did, the key makes this a no-op.
        await _alerts.SendOnceAsync(ctx.Date, $"signal:{D(ctx.Date)}", new Notification(NotificationKind.Signal, AlertComposer.Signal(payload.Signal, _settings, ctx.Plan)), ct).ConfigureAwait(false);

        // Idempotent on the order id: if the entry was already placed this does nothing; if the crash came before it, it is placed now
        // (and refused as too late if the signal is older than the entry-delay limit).
        await _gateway.EnterAsync(payload.Signal, ctx.Plan, payload.Lots, ctx.Date, ct).ConfigureAwait(false);

        // An exit is journaled before it is sold. If the bot died in between, the trade looks closed here while the position is
        // still open, so every recorded exit is offered again; one that was sold is not sold twice.
        for (int i = 0; i < trade.Fills.Count; i++)
        {
            bool closedIt = !trade.IsOpen && i == trade.Fills.Count - 1;
            await _gateway.ExitAsync(payload.Signal, trade.Fills[i], i, closedIt, ctx.Date, ct).ConfigureAwait(false);
        }

        _logger.LogInformation("Restored today's trade from the journal ({Fills} exit(s) so far)", trade.Fills.Count);
    }

    private async Task HandleEventsAsync(DayContext ctx, IReadOnlyList<DayEvent> events, CancellationToken ct)
    {
        foreach (DayEvent evt in events)
        {
            switch (evt)
            {
                case RangeFixed range:
                    string rangeKey = $"range:{D(ctx.Date)}:{range.Underlying.Code}";
                    await _journal.WriteAsync(ctx.Date, JournalKind.RangeFixed, rangeKey, $"{range.Underlying.Code} H {range.Range.High} L {range.Range.Low}", new RangePayload(range.Underlying, range.Range), ct).ConfigureAwait(false);
                    await _alerts.SendOnceAsync(ctx.Date, rangeKey, new Notification(NotificationKind.Range, AlertComposer.Range(range.Underlying, range.Range, _settings)), ct).ConfigureAwait(false);
                    break;

                case SignalSkipped skipped:
                    await _journal.WriteAsync(ctx.Date, JournalKind.SignalSkipped, $"skip:{SignalKey(ctx.Date, skipped.Signal)}", $"{skipped.Signal.Underlying.Code} signal skipped: R {skipped.Decision.Risk} above limit {skipped.Decision.Limit}", skipped.Signal, ct).ConfigureAwait(false);
                    break;

                case SignalSuperseded superseded:
                    await _journal.WriteAsync(ctx.Date, JournalKind.SignalSuperseded, $"superseded:{SignalKey(ctx.Date, superseded.Signal)}", $"{superseded.Signal.Underlying.Code} signal lost to {superseded.Winner.Code}", superseded.Signal, ct).ConfigureAwait(false);
                    break;

                case CandleRejected rejected:
                    await ReportRejectedAsync(ctx, rejected, ct).ConfigureAwait(false);
                    break;

                case SignalAccepted accepted:
                    await OnAcceptedAsync(ctx, accepted.Signal, ct).ConfigureAwait(false);
                    break;
            }
        }
    }

    private async Task ReportRejectedAsync(DayContext ctx, CandleRejected rejected, CancellationToken ct)
    {
        Candle c = rejected.Candle;
        string text = $"{c.Instrument.Underlying.Code} {Ist.TimeOf(c.CloseTime):HH:mm} {c.Interval} candle rejected ({rejected.Reason}): {rejected.Detail}";
        string key = $"reject:{D(ctx.Date)}:{c.Instrument.Underlying.Code}:{c.Interval}:{Ist.TimeOf(c.Start):HH:mm}:{rejected.Reason}";
        if (await _journal.WriteAsync(ctx.Date, JournalKind.CandleRejected, key, text, null, ct).ConfigureAwait(false))
        {
            await _alerts.SendAsync(ctx.Date, new Notification(NotificationKind.Warning, text), ct).ConfigureAwait(false);
        }
    }

    private async Task OnAcceptedAsync(DayContext ctx, Signal signal, CancellationToken ct)
    {
        if (ctx.Trade is not null)
        {
            return; // restored from the journal: already taken, already handled
        }

        // The bot was ready if it was running when this candle's scheduled check came due.
        if (signal.CompletedAt + _options.CandleCloseBuffer < ctx.ReadyAt)
        {
            ctx.State = _dayEngine.MarkMissed(ctx.State);
            await _journal.WriteAsync(ctx.Date, JournalKind.SignalMissed, $"missed:{D(ctx.Date)}", AlertComposer.Missed(signal), signal, ct).ConfigureAwait(false);
            await _alerts.SendOnceAsync(ctx.Date, $"missed:{D(ctx.Date)}", new Notification(NotificationKind.Warning, AlertComposer.Missed(signal)), ct).ConfigureAwait(false);
            return;
        }

        await _journal.WriteAsync(ctx.Date, JournalKind.SignalAccepted, $"signal:{D(ctx.Date)}", $"{signal.Underlying.Code} {signal.Direction} entry {signal.EntryLevel}", signal, ct).ConfigureAwait(false);
        ctx.Plan = await _planner.PlanAsync(signal, ctx.Date, ct).ConfigureAwait(false);
        if (ctx.Plan.Unavailable is { } problem)
        {
            await _journal.WriteAsync(ctx.Date, JournalKind.Warning, null, $"Option details incomplete: {problem}", null, ct).ConfigureAwait(false);
        }

        // The alert is the strategy's trade whatever the sizing says. A sized-out signal is still alerted; no order follows.
        int sized = await _gateway.SizeAsync(signal, ctx.Plan, ctx.Date, ct).ConfigureAwait(false);
        int tradeLots = sized > 0 ? sized : _options.Lots;

        // Journal the trade before alerting, so a crash between the two cannot lose it: a restart sees the trade and sends the alert.
        ctx.Trade = TradeState.Open(signal, tradeLots, _settings.ExitMode);
        await _journal.WriteAsync(ctx.Date, JournalKind.TradeOpened, $"trade:{D(ctx.Date)}", $"{signal.Underlying.Code} trade opened", new TradeOpenedPayload(signal, tradeLots, _settings.ExitMode), ct).ConfigureAwait(false);
        await _alerts.SendOnceAsync(ctx.Date, $"signal:{D(ctx.Date)}", new Notification(NotificationKind.Signal, AlertComposer.Signal(signal, _settings, ctx.Plan)), ct).ConfigureAwait(false);
        await _gateway.EnterAsync(signal, ctx.Plan, sized, ctx.Date, ct).ConfigureAwait(false);
    }

    private async Task FinishAsync(DayContext ctx, CancellationToken ct)
    {
        if (ctx.State.Status == DayStatus.Watching && !ctx.Abandoned)
        {
            DayStep step = _dayEngine.CloseEntryWindow(ctx.State);
            ctx.State = step.State;
            await _journal.WriteAsync(ctx.Date, JournalKind.NoTrade, $"notrade:{D(ctx.Date)}", "No signal by the entry cutoff", null, ct).ConfigureAwait(false);
            await _alerts.SendOnceAsync(ctx.Date, $"notrade:{D(ctx.Date)}", new Notification(NotificationKind.NoTrade, AlertComposer.NoTrade(_settings.EntryCutoff, ctx.Halted)), ct).ConfigureAwait(false);
        }

        if (ctx.Trade is { IsOpen: true } open)
        {
            ctx.Trade = await _monitor.RunAsync(open, ctx.Plan ?? new OptionPlan(null, null, null, "no plan"), ctx.Date, ct, t =>
            {
                ctx.Trade = t;
                Publish(ctx);
            }).ConfigureAwait(false);
        }

        if (ctx.Trade is { IsOpen: false } && ctx.State.Status == DayStatus.TradeOpen)
        {
            ctx.State = _dayEngine.OnTradeClosed(ctx.State);
        }

        Publish(ctx);
        await _clock.DelayUntilAsync(Ist.At(ctx.Date, _options.SummaryTime), ct).ConfigureAwait(false);
        await SendSummaryAsync(ctx, ct).ConfigureAwait(false);
    }

    private async Task SendSummaryAsync(DayContext ctx, CancellationToken ct)
    {
        ClosedTrade? today = ctx.Trade is { IsOpen: false } closed
            ? new ClosedTrade(closed.Signal.Underlying.Code, closed.Signal.Direction, closed.Fills[^1].Reason, closed.ResultInR!.Value)
            : null;

        IReadOnlyList<JournalEntry> closedTrades = await _journal.Journal.ReadMonthAsync(MonthRef.Of(ctx.Date), JournalKind.TradeClosed, ct).ConfigureAwait(false);
        decimal[] results = closedTrades.Where(e => e.PayloadJson is not null).Select(e => JournalJson.Deserialize<ClosedTrade>(e.PayloadJson!).ResultInR).ToArray();
        var month = new MonthSummary(results.Length, results.Count(r => r > 0), results.Count(r => r <= 0), results.Sum());

        string text = AlertComposer.Summary(ctx.Date, today, ctx.State.Status == DayStatus.Missed, month);
        if (TradingMode.For(_options.Mode) is { } trading)
        {
            IReadOnlyList<DatedRupeeTrade> monthOrders = await _performance.RupeeTradesAsync(trading, MonthRef.Of(ctx.Date).FirstDay, ctx.Date, ct).ConfigureAwait(false);
            RupeeResult? ordersToday = monthOrders.LastOrDefault(p => p.Day == ctx.Date)?.Result;
            text += "\n" + OrderComposer.SummaryLine(trading.Title, ordersToday, monthOrders.Select(p => p.Result).ToArray());
        }

        await _journal.WriteAsync(ctx.Date, JournalKind.DaySummary, $"summary:{D(ctx.Date)}", text.Split('\n')[0], null, ct).ConfigureAwait(false);
        await _alerts.SendOnceAsync(ctx.Date, $"summary:{D(ctx.Date)}", new Notification(NotificationKind.Summary, text), ct).ConfigureAwait(false);
        await _weekly.SendIfDueAsync(ctx.Date, ct).ConfigureAwait(false);
    }

    private void Publish(DayContext ctx) =>
        _snapshot.Update(new SessionSnapshotData(
            ctx.Date,
            ctx.State.Status,
            ctx.Halted,
            ctx.State.Order.Select(u =>
            {
                UnderlyingState s = ctx.State.Underlyings[u];
                return new UnderlyingSnapshot(u.Code, s.Range, s.Up, s.Down);
            }).ToArray(),
            ctx.Trade));

    private static DateTimeOffset FloorToFiveMinutes(DateTimeOffset moment)
    {
        long ticks = Ist.ToIst(moment).Ticks;
        return new DateTimeOffset(ticks - (ticks % FiveMinutes.Ticks), Ist.Offset);
    }

    private static string D(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string SignalKey(DateOnly date, Signal s) =>
        $"{D(date)}:{s.Underlying.Code}:{Ist.TimeOf(s.CompletedAt):HH:mm}:{s.Direction}";

    /// <summary>The mutable state of one day. It never leaves this class.</summary>
    private sealed class DayContext(DateOnly date, DayState state, DateTimeOffset rangeEnd, DateTimeOffset cutoff)
    {
        public DateOnly Date { get; } = date;

        public DayState State { get; set; } = state;

        public DateTimeOffset RangeEnd { get; } = rangeEnd;

        public DateTimeOffset Cutoff { get; } = cutoff;

        public DateTimeOffset NextBoundary { get; set; } = rangeEnd;

        public DateTimeOffset ReadyAt { get; set; }

        public bool Halted { get; set; }

        public bool Abandoned { get; set; }

        public TradeState? Trade { get; set; }

        public OptionPlan? Plan { get; set; }
    }
}
