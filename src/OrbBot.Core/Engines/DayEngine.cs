using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;
using OrbBot.Core.Time;

namespace OrbBot.Core.Engines;

/// <summary>
/// Runs one trading day across all watched underlyings (spec section 3.7): one trade a day, the first index to
/// signal wins, the tie-break wins a shared close, any exit ends the day, and "no trade today" is reported once.
/// Pure: the live orchestrator and the backtester drive it with the same calls, so they decide identically.
/// </summary>
public sealed class DayEngine
{
    private readonly OrbSettings _settings;
    private readonly OrbSignalEngine _signalEngine;

    /// <summary>Creates the engine.</summary>
    /// <param name="settings">Validated strategy settings.</param>
    /// <param name="signalEngine">The per-underlying signal engine.</param>
    public DayEngine(OrbSettings settings, OrbSignalEngine signalEngine)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(signalEngine);
        _settings = settings;
        _signalEngine = signalEngine;
    }

    /// <summary>Starts a day.</summary>
    /// <param name="tradeDate">The IST trading date.</param>
    /// <param name="calendar">The trading calendar.</param>
    /// <returns>
    /// A day that watches every enabled underlying whose exchange trades that date. If none does (weekend, holiday,
    /// special session) the status is <see cref="DayStatus.NotTradingDay"/> and the day produces no events at all.
    /// </returns>
    public DayState StartDay(DateOnly tradeDate, ITradingCalendar calendar)
    {
        ArgumentNullException.ThrowIfNull(calendar);

        Underlying[] watched = _settings.Underlyings
            .Where(u => u.Enabled && calendar.IsTradingDay(u.Underlying.Exchange, tradeDate))
            .Select(u => u.Underlying)
            .OrderByDescending(u => string.Equals(u.Code, _settings.TieBreak, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        return new DayState(
            tradeDate,
            watched.Length == 0 ? DayStatus.NotTradingDay : DayStatus.Watching,
            new DayBudget(_settings.MaxTradesPerDay, 0),
            watched,
            watched.ToImmutableDictionary(u => u, UnderlyingState.Initial),
            null);
    }

    /// <summary>
    /// Feeds closed candles. Candles are processed in close-time order; at a shared close the tie-break underlying is
    /// evaluated first, and within an underlying the 5-minute candle comes before the 15-minute candle. The first
    /// accepted signal takes the day; anything after it is ignored (a signal on the same close is reported as superseded).
    /// </summary>
    /// <param name="state">The day before these candles.</param>
    /// <param name="candles">Closed candles of any watched underlying, in any order.</param>
    /// <returns>The new day state and what was decided.</returns>
    public DayStep OnCandlesClosed(DayState state, IReadOnlyList<Candle> candles)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(candles);

        var events = new List<DayEvent>();
        if (state.Status != DayStatus.Watching)
        {
            return new DayStep(state, events);
        }

        List<Candle> routable = RouteCandles(state, candles, events);
        foreach (IGrouping<DateTimeOffset, Candle> closeGroup in routable.GroupBy(c => c.CloseTime).OrderBy(g => g.Key))
        {
            state = EvaluateCloseGroup(state, closeGroup.ToList(), events);
            if (state.Status != DayStatus.Watching)
            {
                break;
            }
        }

        return new DayStep(state, events);
    }

    /// <summary>
    /// Closes the entry window. Call it once the candles closing at the entry cutoff have been fed in.
    /// </summary>
    /// <param name="state">The day.</param>
    /// <returns>
    /// <see cref="NoTradeToday"/> exactly once if no trade was taken; later calls, and days that traded or are not
    /// trading days, produce no event.
    /// </returns>
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Engines are injected dependencies; callers use one uniform instance API.")]
    public DayStep CloseEntryWindow(DayState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        return state.Status == DayStatus.Watching
            ? new DayStep(state with { Status = DayStatus.NoTrade }, [new NoTradeToday(state.Date)])
            : new DayStep(state, []);
    }

    /// <summary>Records that the day's trade has fully exited. Any exit ends the day: no reverse trade, no second attempt.</summary>
    /// <param name="state">The day with an open trade.</param>
    /// <returns>The completed day.</returns>
    /// <exception cref="InvalidOperationException">No trade is open.</exception>
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Engines are injected dependencies; callers use one uniform instance API.")]
    public DayState OnTradeClosed(DayState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        return state.Status == DayStatus.TradeOpen
            ? state with { Status = DayStatus.Completed }
            : throw new InvalidOperationException($"Cannot close a trade while the day is {state.Status}.");
    }

    /// <summary>
    /// Records that the signal that just took the day was not traded because the bot was not ready when it completed
    /// (a late login or start). No entry is made and the day is over (spec section 3.7 default for missed signals).
    /// </summary>
    /// <param name="state">The day in which a signal was just accepted.</param>
    /// <returns>The day, now over.</returns>
    /// <exception cref="InvalidOperationException">No signal has been accepted.</exception>
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Engines are injected dependencies; callers use one uniform instance API.")]
    public DayState MarkMissed(DayState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        return state.Status == DayStatus.TradeOpen
            ? state with { Status = DayStatus.Missed }
            : throw new InvalidOperationException($"Cannot mark a signal missed while the day is {state.Status}.");
    }

    private static List<Candle> RouteCandles(DayState state, IReadOnlyList<Candle> candles, List<DayEvent> events)
    {
        var routable = new List<Candle>();
        foreach (Candle candle in candles)
        {
            if (Ist.DateOf(candle.Start) != state.Date)
            {
                events.Add(new CandleRejected(candle, RejectReason.WrongDay, $"candle is from {Ist.DateOf(candle.Start)}, today is {state.Date}"));
            }
            else if (!state.Underlyings.ContainsKey(candle.Instrument.Underlying))
            {
                events.Add(new CandleRejected(candle, RejectReason.UnknownUnderlying, $"{candle.Instrument.Underlying.Code} is not watched today"));
            }
            else
            {
                routable.Add(candle);
            }
        }

        return routable;
    }

    private DayState EvaluateCloseGroup(DayState state, List<Candle> closeGroup, List<DayEvent> events)
    {
        foreach (Underlying underlying in state.Order)
        {
            List<Candle> mine = closeGroup.Where(c => c.Instrument.Underlying == underlying).ToList();
            if (mine.Count == 0)
            {
                continue;
            }

            EngineStep step = _signalEngine.OnCandlesClosed(state.Underlyings[underlying], mine);
            state = state with { Underlyings = state.Underlyings.SetItem(underlying, step.State) };

            foreach (DayEvent evt in step.Events)
            {
                if (evt is SignalAccepted accepted)
                {
                    state = TakeOrSupersede(state, underlying, accepted, events);
                }
                else
                {
                    events.Add(evt);
                }
            }
        }

        return state;
    }

    private static DayState TakeOrSupersede(DayState state, Underlying underlying, SignalAccepted accepted, List<DayEvent> events)
    {
        if (state.Status == DayStatus.Watching && state.Budget.HasRoom)
        {
            events.Add(accepted);
            return state with { Status = DayStatus.TradeOpen, Budget = state.Budget.Spend(), TradedUnderlying = underlying };
        }

        events.Add(new SignalSuperseded(accepted.Signal, state.TradedUnderlying ?? underlying));
        return state;
    }
}
