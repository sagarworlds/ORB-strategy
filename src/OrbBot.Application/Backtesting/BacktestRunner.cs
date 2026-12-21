using Microsoft.Extensions.Logging;
using OrbBot.Core.Domain;
using OrbBot.Core.Engines;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;
using OrbBot.Core.Time;

namespace OrbBot.Application.Backtesting;

/// <summary>
/// Runs the owner's rules over historical candles with the same engines the live bot uses (spec section 6).
/// Only the data source differs. Signals come from 5- and 15-minute candles, exits are simulated on 1-minute
/// candles where available and otherwise on 5-minute candles, and a stop and a target in one candle resolve as
/// a stop. The run is deterministic: the same data and settings always give the same result.
/// </summary>
public sealed class BacktestRunner
{
    private readonly ICandleSource _source;
    private readonly ITradingCalendar _calendar;
    private readonly OrbSettings _settings;
    private readonly ILogger<BacktestRunner> _logger;
    private readonly DayEngine _dayEngine;
    private readonly ExitEngine _exitEngine;

    /// <summary>Creates a runner.</summary>
    /// <param name="source">Where candles come from (CSV files, or a broker's history).</param>
    /// <param name="calendar">The trading calendar.</param>
    /// <param name="settings">Validated strategy settings.</param>
    /// <param name="logger">Logger.</param>
    public BacktestRunner(ICandleSource source, ITradingCalendar calendar, OrbSettings settings, ILogger<BacktestRunner> logger)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);
        _source = source;
        _calendar = calendar;
        _settings = settings;
        _logger = logger;
        _dayEngine = new DayEngine(settings, new OrbSignalEngine(settings, new RiskFilter()));
        _exitEngine = new ExitEngine(settings);
    }

    /// <summary>Runs the backtest.</summary>
    /// <param name="request">The date range and lots.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The result.</returns>
    /// <exception cref="ArgumentException">The range is empty or the lots do not suit the exit mode.</exception>
    /// <exception cref="MarketDataException">The candle source failed.</exception>
    public async Task<BacktestResult> RunAsync(BacktestRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.To < request.From)
        {
            throw new ArgumentException("The end date is before the start date.", nameof(request));
        }

        if (_settings.ExitMode == ExitMode.Runners && request.Lots < 2)
        {
            throw new ArgumentException("Runners mode needs at least 2 lots.", nameof(request));
        }

        Underlying[] underlyings = _settings.Underlyings.Where(u => u.Enabled).Select(u => u.Underlying).ToArray();
        Dictionary<(Underlying, CandleInterval), ILookup<DateOnly, Candle>> data = await LoadAsync(underlyings, request, ct).ConfigureAwait(false);

        var run = new RunState();
        for (DateOnly date = request.From; date <= request.To; date = date.AddDays(1))
        {
            RunDay(date, request, data, run);
        }

        return new BacktestResult(
            request,
            _settings,
            underlyings,
            run.DaysEvaluated,
            run.Excluded,
            run.Signals,
            run.Trades,
            run.Unresolved,
            run.Rejections.OrderBy(r => r.Key).ToArray(),
            run.Notes);
    }

    private async Task<Dictionary<(Underlying, CandleInterval), ILookup<DateOnly, Candle>>> LoadAsync(
        Underlying[] underlyings, BacktestRequest request, CancellationToken ct)
    {
        DateTimeOffset from = Ist.At(request.From, TimeOnly.MinValue);
        DateTimeOffset toExclusive = Ist.At(request.To.AddDays(1), TimeOnly.MinValue);
        var data = new Dictionary<(Underlying, CandleInterval), ILookup<DateOnly, Candle>>();

        foreach (Underlying underlying in underlyings)
        {
            foreach (CandleInterval interval in new[] { CandleInterval.FifteenMinutes, CandleInterval.FiveMinutes, CandleInterval.OneMinute })
            {
                IReadOnlyList<Candle> candles = await _source
                    .GetCandlesAsync(InstrumentRef.Spot(underlying), interval, from, toExclusive, ct)
                    .ConfigureAwait(false);
                int loaded = candles.Count;
                string code = underlying.Code;
                _logger.LogInformation("Loaded {Count} {Interval} candles for {Underlying}", loaded, interval, code);
                data[(underlying, interval)] = candles.ToLookup(c => Ist.DateOf(c.Start));
            }
        }

        return data;
    }

    private void RunDay(DateOnly date, BacktestRequest request, Dictionary<(Underlying, CandleInterval), ILookup<DateOnly, Candle>> data, RunState run)
    {
        DayState state = _dayEngine.StartDay(date, _calendar);
        if (state.Status == DayStatus.NotTradingDay)
        {
            run.Excluded.Add(new ExcludedDay(date, date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? ExcludedReason.Weekend : ExcludedReason.Holiday));
            return;
        }

        List<Underlying> withRange = state.Order.Where(u => HasRangeCandle(data, u, date)).ToList();
        if (withRange.Count == 0)
        {
            run.Excluded.Add(new ExcludedDay(date, ExcludedReason.NoData));
            return;
        }

        foreach (Underlying missing in state.Order.Except(withRange))
        {
            run.Notes.Add($"{date:yyyy-MM-dd} {missing.Code}: no opening range candle, so it could not signal that day");
        }

        run.DaysEvaluated++;
        Candle[] signalCandles = state.Order
            .SelectMany(u => data[(u, CandleInterval.FiveMinutes)][date].Concat(data[(u, CandleInterval.FifteenMinutes)][date]))
            .ToArray();

        DayStep step = _dayEngine.OnCandlesClosed(state, signalCandles);
        Record(date, step.Events, run);

        SignalAccepted? accepted = step.Events.OfType<SignalAccepted>().SingleOrDefault();
        if (accepted is null)
        {
            // Closing the window is what the live bot does at 14:00; here it only keeps the day state honest.
            _ = _dayEngine.CloseEntryWindow(step.State);
            return;
        }

        SimulateTrade(date, accepted.Signal, request.Lots, data, run);
    }

    private bool HasRangeCandle(Dictionary<(Underlying, CandleInterval), ILookup<DateOnly, Candle>> data, Underlying underlying, DateOnly date) =>
        data[(underlying, CandleInterval.FifteenMinutes)][date].Any(c => Ist.TimeOf(c.Start) == _settings.RangeStart);

    private static void Record(DateOnly date, IReadOnlyList<DayEvent> events, RunState run)
    {
        foreach (DayEvent evt in events)
        {
            switch (evt)
            {
                case SignalAccepted a:
                    run.Signals.Add(ToRecord(date, a.Signal, SignalOutcome.Taken, null, string.Empty));
                    break;
                case SignalSkipped s:
                    run.Signals.Add(ToRecord(date, s.Signal, SignalOutcome.Skipped, s.Decision.Reason, $"R {s.Decision.Risk:0.##} above limit {s.Decision.Limit:0.##}"));
                    break;
                case SignalSuperseded x:
                    run.Signals.Add(ToRecord(date, x.Signal, SignalOutcome.Superseded, null, $"{x.Winner.Code} took the day's trade"));
                    break;
                case CandleRejected r:
                    run.Rejections[r.Reason] = run.Rejections.GetValueOrDefault(r.Reason) + 1;
                    break;
            }
        }
    }

    private static SignalRecord ToRecord(DateOnly date, Signal signal, SignalOutcome outcome, SkipReason? reason, string detail) =>
        new(date, signal.Underlying, signal.Direction, signal.CompletedAt, signal.EntryLevel, signal.R, signal.Levels.Stop, outcome, reason, detail);

    private void SimulateTrade(DateOnly date, Signal signal, int lots, Dictionary<(Underlying, CandleInterval), ILookup<DateOnly, Candle>> data, RunState run)
    {
        foreach (CandleInterval interval in new[] { CandleInterval.OneMinute, CandleInterval.FiveMinutes })
        {
            Candle[] candles = data[(signal.Underlying, interval)][date]
                .Where(c => c.CloseTime > signal.CompletedAt)
                .OrderBy(c => c.Start)
                .ToArray();

            TradeState trade = TradeState.Open(signal, lots, _settings.ExitMode);
            foreach (Candle candle in candles)
            {
                trade = _exitEngine.OnCandle(trade, candle).State;
                if (!trade.IsOpen)
                {
                    break;
                }
            }

            if (!trade.IsOpen)
            {
                ExitFill last = trade.Fills[^1];
                run.Trades.Add(new BacktestTrade(
                    date, signal, lots, last.Reason, last.Time, last.Level, trade.ResultInR!.Value,
                    interval == CandleInterval.OneMinute ? ExitGranularity.OneMinute : ExitGranularity.FiveMinute));
                return;
            }
        }

        // Neither granularity reached the time exit, so the outcome is unknown. Never guess it (spec section 2).
        string tradedCode = signal.Underlying.Code;
        _logger.LogWarning("Trade on {Date} {Underlying} could not be resolved: exit candles end before the time exit", date, tradedCode);
        run.Unresolved.Add(new UnresolvedTrade(date, signal));
    }

    private sealed class RunState
    {
        public int DaysEvaluated { get; set; }

        public List<ExcludedDay> Excluded { get; } = [];

        public List<SignalRecord> Signals { get; } = [];

        public List<BacktestTrade> Trades { get; } = [];

        public List<UnresolvedTrade> Unresolved { get; } = [];

        public Dictionary<RejectReason, int> Rejections { get; } = [];

        public List<string> Notes { get; } = [];
    }
}
