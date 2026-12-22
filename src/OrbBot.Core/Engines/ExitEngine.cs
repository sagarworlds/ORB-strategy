using System.Diagnostics.CodeAnalysis;
using OrbBot.Core.Domain;
using OrbBot.Core.Settings;
using OrbBot.Core.Time;

namespace OrbBot.Core.Engines;

/// <summary>
/// Decides exits on index prices (spec section 3.6). Exits are checked on every price update, never on candle
/// closes, and never use option premiums. Pure: the caller supplies prices and times.
/// </summary>
public sealed class ExitEngine
{
    private readonly OrbSettings _settings;

    /// <summary>Creates the engine.</summary>
    /// <param name="settings">Validated strategy settings (time exit).</param>
    public ExitEngine(OrbSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    /// <summary>Whether the time exit is due.</summary>
    /// <param name="time">The time.</param>
    /// <returns>True from the time-exit time onwards.</returns>
    public bool IsTimeExitDue(DateTimeOffset time) => Ist.TimeOf(time) >= _settings.TimeExit;

    /// <summary>Feeds one live index price.</summary>
    /// <param name="state">The trade before the update.</param>
    /// <param name="price">The index price.</param>
    /// <param name="time">When the price was observed (IST).</param>
    /// <returns>
    /// The updated trade and its events. The stop is checked first, then the targets, then the time exit. Exits use
    /// the observed price, so a gap through the stop records the real, worse level.
    /// </returns>
    public ExitStep OnPrice(TradeState state, decimal price, DateTimeOffset time)
    {
        ArgumentNullException.ThrowIfNull(state);
        var events = new List<ExitEvent>();

        TradeState next = Advance(state, new Sweep(price, price, FillAtLevels: false, Open: null), time, events);
        next = ExitAtTimeLimit(next, price, time, events);
        return new ExitStep(next, events);
    }

    /// <summary>
    /// Simulates a trade across one candle, for backtests. The candle's path is unknown, so the engine assumes the
    /// worst order: price visits the adverse extreme, then the favourable one, then the adverse one again. This
    /// makes "stop and T1 inside one candle" a stop (spec section 6) and lets a stop moved by a target in Runners
    /// mode be tested against the same candle's adverse extreme.
    /// </summary>
    /// <param name="state">The trade before the candle.</param>
    /// <param name="candle">A candle of the signal instrument that starts after the entry (1-minute where available).</param>
    /// <returns>
    /// The updated trade and its events. Exits are recorded at the stop or target level and the candle's close
    /// time; a candle that opens already beyond the stop fills at its open. A time exit uses the candle's close.
    /// Candles that close at or before the entry are ignored.
    /// </returns>
    /// <exception cref="ArgumentException">The candle is internally inconsistent; validate candles before simulating.</exception>
    public ExitStep OnCandle(TradeState state, Candle candle)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(candle);

        string? problem = CandleValidator.FindProblem(candle);
        if (problem is not null)
        {
            throw new ArgumentException($"Cannot simulate exits on an invalid candle: {problem}.", nameof(candle));
        }

        if (!state.IsOpen || candle.CloseTime <= state.Signal.CompletedAt)
        {
            return new ExitStep(state, []);
        }

        var events = new List<ExitEvent>();
        int sign = state.Signal.Direction.Sign();
        decimal adverse = sign > 0 ? candle.Low : candle.High;
        decimal favourable = sign > 0 ? candle.High : candle.Low;

        TradeState next = Advance(state, new Sweep(adverse, favourable, FillAtLevels: true, candle.Open), candle.CloseTime, events);
        next = ExitAtTimeLimit(next, candle.Close, candle.CloseTime, events);
        return new ExitStep(next, events);
    }

    /// <summary>Exits everything that is open at a given price, for the kill switch or a manual exit.</summary>
    /// <param name="state">The trade.</param>
    /// <param name="reason">Why: <see cref="ExitReason.KillSwitch"/> or <see cref="ExitReason.Manual"/>.</param>
    /// <param name="price">The index price at the exit.</param>
    /// <param name="time">When (IST).</param>
    /// <returns>The closed trade and its exit event; unchanged when nothing was open.</returns>
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Engines are injected dependencies; callers use one uniform instance API.")]
    public ExitStep ExitNow(TradeState state, ExitReason reason, decimal price, DateTimeOffset time)
    {
        ArgumentNullException.ThrowIfNull(state);
        var events = new List<ExitEvent>();
        return new ExitStep(CloseAll(state, reason, price, time, events), events);
    }

    private static TradeState Advance(TradeState state, Sweep sweep, DateTimeOffset time, List<ExitEvent> events)
    {
        // A candle that opens already beyond the stop fills at its open, not at the better stop level. Only the
        // stop in force at the start of the candle can be gapped through.
        bool firstCheck = true;
        int sign = state.Signal.Direction.Sign();

        while (state.IsOpen)
        {
            if (sign * (sweep.Adverse - state.StopLevel) <= 0)
            {
                decimal fill = !sweep.FillAtLevels ? sweep.Adverse
                    : firstCheck && sweep.Open is { } open && sign * (open - state.StopLevel) <= 0 ? open
                    : state.StopLevel;
                return CloseAll(state, ExitReason.Stop, fill, time, events);
            }

            firstCheck = false;
            TradeLevels levels = state.Signal.Levels;

            if (state.Mode == ExitMode.BookAtT1)
            {
                return Reached(sign, sweep.Favourable, levels.T1)
                    ? CloseAll(state, ExitReason.T1, sweep.FillAtLevels ? levels.T1 : sweep.Favourable, time, events)
                    : state;
            }

            if (!state.T1Reached && Reached(sign, sweep.Favourable, levels.T1))
            {
                state = ExitHalfAtT1(state, sweep.FillAtLevels ? levels.T1 : sweep.Favourable, time, events);
            }
            else if (state.T1Reached && !state.T2Reached && Reached(sign, sweep.Favourable, levels.T2))
            {
                events.Add(new StopMoved(time, state.StopLevel, levels.T1, ExitReason.T2));
                state = state.WithStop(levels.T1, t1Reached: true, t2Reached: true);
            }
            else if (state.T1Reached && Reached(sign, sweep.Favourable, levels.T3))
            {
                return CloseAll(state, ExitReason.T3, sweep.FillAtLevels ? levels.T3 : sweep.Favourable, time, events);
            }
            else
            {
                return state;
            }
        }

        return state;
    }

    private static TradeState ExitHalfAtT1(TradeState state, decimal level, DateTimeOffset time, List<ExitEvent> events)
    {
        // Half the lots, rounded down (spec section 3.6); TradeState.Open guarantees at least 2 lots in Runners mode.
        int lots = state.Lots / 2;
        var fill = new ExitFill(ExitReason.T1, level, Ist.ToIst(time), lots, state.Signal.ResultInR(level));
        TradeState next = state.WithFill(fill);
        events.Add(new PositionExited(fill.Time, fill, TradeClosed: false));

        decimal entry = state.Signal.EntryLevel;
        events.Add(new StopMoved(fill.Time, state.StopLevel, entry, ExitReason.T1));
        return next.WithStop(entry, t1Reached: true, t2Reached: false);
    }

    private TradeState ExitAtTimeLimit(TradeState state, decimal price, DateTimeOffset time, List<ExitEvent> events) =>
        state.IsOpen && Ist.TimeOf(time) >= _settings.TimeExit
            ? CloseAll(state, ExitReason.Time, price, time, events)
            : state;

    private static TradeState CloseAll(TradeState state, ExitReason reason, decimal level, DateTimeOffset time, List<ExitEvent> events)
    {
        if (!state.IsOpen)
        {
            return state;
        }

        var fill = new ExitFill(reason, level, Ist.ToIst(time), state.RemainingLots, state.Signal.ResultInR(level));
        events.Add(new PositionExited(fill.Time, fill, TradeClosed: true));
        return state.WithFill(fill);
    }

    private static bool Reached(int sign, decimal favourable, decimal target) => sign * (favourable - target) >= 0;

    /// <summary>
    /// The prices to test in one update: a live tick has one price; a candle has an adverse and a favourable extreme.
    /// </summary>
    private readonly record struct Sweep(decimal Adverse, decimal Favourable, bool FillAtLevels, decimal? Open);
}
