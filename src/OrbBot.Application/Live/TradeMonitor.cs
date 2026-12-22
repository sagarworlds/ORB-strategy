using Microsoft.Extensions.Logging;
using OrbBot.Application.Execution;
using OrbBot.Core.Domain;
using OrbBot.Core.Engines;
using OrbBot.Core.Ports;
using OrbBot.Core.Time;

namespace OrbBot.Application.Live;

/// <summary>
/// Watches an open trade on the index and feeds every price to the exit engine (spec section 3.6). Exits are decided on
/// index prices only; the option's price is read for the alert, never for the decision. Every exit is journaled and
/// alerted exactly once, so a restart can pick the trade up where it left off.
/// </summary>
public sealed class TradeMonitor
{
    private readonly IQuoteSource _quotes;
    private readonly ExitEngine _exit;
    private readonly JournalWriter _journal;
    private readonly AlertService _alerts;
    private readonly FailureTracker _failures;
    private readonly IExecutionGateway _gateway;
    private readonly IKillSwitch _kill;
    private readonly TimeProvider _clock;
    private readonly LiveOptions _options;
    private readonly ILogger<TradeMonitor> _logger;

    /// <summary>Creates the monitor.</summary>
    /// <param name="quotes">The price source.</param>
    /// <param name="exit">The exit engine.</param>
    /// <param name="journal">The journal writer.</param>
    /// <param name="alerts">The alert service.</param>
    /// <param name="failures">Counts failures in a row.</param>
    /// <param name="gateway">Places the exit orders when orders are being placed.</param>
    /// <param name="kill">The kill switch, which exits the trade when orders are being placed.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="options">Timing settings.</param>
    /// <param name="logger">Logger.</param>
    public TradeMonitor(IQuoteSource quotes, ExitEngine exit, JournalWriter journal, AlertService alerts, FailureTracker failures, IExecutionGateway gateway, IKillSwitch kill, TimeProvider clock, LiveOptions options, ILogger<TradeMonitor> logger)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(kill);
        ArgumentNullException.ThrowIfNull(quotes);
        ArgumentNullException.ThrowIfNull(exit);
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(alerts);
        ArgumentNullException.ThrowIfNull(failures);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        _quotes = quotes;
        _exit = exit;
        _journal = journal;
        _alerts = alerts;
        _failures = failures;
        _gateway = gateway;
        _kill = kill;
        _clock = clock;
        _options = options;
        _logger = logger;
    }

    /// <summary>Runs until the trade closes, or until the summary time if no price can be had.</summary>
    /// <param name="trade">The open trade.</param>
    /// <param name="plan">The option plan, used to read the option's price for exit alerts.</param>
    /// <param name="day">The trading date.</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="onUpdate">Called with the trade after each price, so the status command can show it; optional.</param>
    /// <returns>The trade after the last update; still open only if no price arrived before the summary time.</returns>
    public async Task<TradeState> RunAsync(TradeState trade, OptionPlan plan, DateOnly day, CancellationToken ct, Action<TradeState>? onUpdate = null)
    {
        ArgumentNullException.ThrowIfNull(trade);
        ArgumentNullException.ThrowIfNull(plan);

        DateTimeOffset giveUpAt = Ist.At(day, _options.SummaryTime);
        DateTimeOffset lastGoodPrice = _clock.GetUtcNow();
        bool staleAlerted = false;
        InstrumentRef index = InstrumentRef.Spot(trade.Signal.Underlying);

        while (trade.IsOpen)
        {
            DateTimeOffset now = _clock.GetUtcNow();
            if (now >= giveUpAt)
            {
                await _journal.WriteAsync(day, JournalKind.Error, null, "No index price could be read before the summary time; the trade was left open", null, ct).ConfigureAwait(false);
                await _alerts.SendAsync(day, new Notification(NotificationKind.Warning, $"{trade.Signal.Underlying.Code}: no price could be read, the trade may still be open · check it manually"), ct).ConfigureAwait(false);
                return trade;
            }

            try
            {
                Quote quote = await _quotes.GetQuoteAsync(index, ct).ConfigureAwait(false);
                _failures.RecordSuccess();
                lastGoodPrice = now;
                staleAlerted = false;

                // With orders in play the kill switch also closes the position (spec section 5.3); in alerts-only mode it never does.
                ExitStep step = _options.ExitOnKillSwitch && _kill.IsTriggered
                    ? _exit.ExitNow(trade, ExitReason.KillSwitch, quote.LastTradedPrice, now)
                    : _exit.OnPrice(trade, quote.LastTradedPrice, now);
                trade = await ApplyAsync(trade, step, plan, day, ct).ConfigureAwait(false);
                onUpdate?.Invoke(trade);
            }
            catch (MarketDataException ex)
            {
                string code = trade.Signal.Underlying.Code;
                _logger.LogWarning(ex, "Reading the {Underlying} price failed ({Failure})", code, ex.Failure);
                await _failures.RecordFailureAsync(day, "Price feed", ex.Message, ct).ConfigureAwait(false);

                // Flat by the time exit, and out on the kill switch, even when there is no price to decide anything with.
                if (_exit.IsTimeExitDue(now))
                {
                    await _gateway.FlattenAsync(trade.Signal, ExitReason.Time, day, ct).ConfigureAwait(false);
                }
                else if (_options.ExitOnKillSwitch && _kill.IsTriggered)
                {
                    await _gateway.FlattenAsync(trade.Signal, ExitReason.KillSwitch, day, ct).ConfigureAwait(false);
                }

                if (!staleAlerted && now - lastGoodPrice >= _options.StaleFeedAfter)
                {
                    staleAlerted = true;
                    await _alerts.SendAsync(day, new Notification(NotificationKind.Warning, AlertComposer.StaleFeed(now - lastGoodPrice)), ct).ConfigureAwait(false);
                }
            }

            if (trade.IsOpen)
            {
                // The safety net is the broker's, so it is looked after whether or not the price feed is answering.
                await _gateway.ProtectAsync(trade.Signal, trade.StopLevel, day, ct).ConfigureAwait(false);
                await _clock.DelayAsync(_options.PricePollInterval, ct).ConfigureAwait(false);
            }
        }

        return trade;
    }

    private async Task<TradeState> ApplyAsync(TradeState before, ExitStep step, OptionPlan plan, DateOnly day, CancellationToken ct)
    {
        int fillIndex = before.Fills.Count;
        foreach (ExitEvent evt in step.Events)
        {
            switch (evt)
            {
                case PositionExited exited:
                    decimal? ltp = await TryOptionPriceAsync(plan, ct).ConfigureAwait(false);
                    string exitKey = $"exit:{day:yyyy-MM-dd}:{fillIndex}";
                    await _journal.WriteAsync(day, JournalKind.ExitRecorded, exitKey, $"{exited.Fill.Reason} at {exited.Fill.Level}", new ExitRecordedPayload(exited.Fill, ltp), ct).ConfigureAwait(false);
                    await _alerts.SendOnceAsync(day, exitKey, new Notification(NotificationKind.Exit, AlertComposer.Exit(before.Signal, exited.Fill, exited.TradeClosed, ltp)), ct).ConfigureAwait(false);
                    await _gateway.ExitAsync(before.Signal, exited.Fill, fillIndex, exited.TradeClosed, day, ct).ConfigureAwait(false);
                    fillIndex++;
                    break;

                case StopMoved moved:
                    string moveKey = $"stopmove:{day:yyyy-MM-dd}:{moved.Trigger}";
                    await _journal.WriteAsync(day, JournalKind.StopMoved, moveKey, $"stop {moved.From} to {moved.To}", new StopMovedPayload(moved.From, moved.To, moved.Trigger), ct).ConfigureAwait(false);
                    if (moved.Trigger == ExitReason.T2)
                    {
                        await _alerts.SendOnceAsync(day, moveKey, new Notification(NotificationKind.Exit, AlertComposer.StopMoved(before.Signal, before.Signal.Levels.T2, moved.Time, moved.To)), ct).ConfigureAwait(false);
                    }

                    break;
            }
        }

        if (!step.State.IsOpen)
        {
            ExitFill last = step.State.Fills[^1];
            await _journal.WriteAsync(
                day,
                JournalKind.TradeClosed,
                $"closed:{day:yyyy-MM-dd}",
                $"{step.State.Signal.Underlying.Code} closed {last.Reason} {AlertComposer.R(step.State.ResultInR!.Value)}",
                new ClosedTrade(step.State.Signal.Underlying.Code, step.State.Signal.Direction, last.Reason, step.State.ResultInR!.Value),
                ct).ConfigureAwait(false);
        }

        return step.State;
    }

    private async Task<decimal?> TryOptionPriceAsync(OptionPlan plan, CancellationToken ct)
    {
        if (plan.Option is null)
        {
            return null;
        }

        try
        {
            return (await _quotes.GetQuoteAsync(plan.Option, ct).ConfigureAwait(false)).LastTradedPrice;
        }
        catch (MarketDataException ex)
        {
            // The option price is only for the message; the exit has already been decided on the index.
            _logger.LogWarning(ex, "Could not read the option price for the exit alert ({Failure})", ex.Failure);
            return null;
        }
    }
}
