using OrbBot.Core.Domain;
using OrbBot.Core.Settings;
using OrbBot.Core.Time;

namespace OrbBot.Core.Engines;

/// <summary>
/// Turns closed candles into signals for one underlying (spec sections 3.2 to 3.4). It is a pure function
/// of its state and its input: no clock, no I/O, no randomness, so a replay always gives the same answer.
/// </summary>
public sealed class OrbSignalEngine
{
    private readonly OrbSettings _settings;
    private readonly IRiskFilter _riskFilter;

    /// <summary>Creates the engine.</summary>
    /// <param name="settings">Validated strategy settings.</param>
    /// <param name="riskFilter">The skip filter applied to each completed signal.</param>
    public OrbSignalEngine(OrbSettings settings, IRiskFilter riskFilter)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(riskFilter);
        _settings = settings;
        _riskFilter = riskFilter;
    }

    /// <summary>
    /// Evaluates the candles of one underlying that closed at the same moment. At a shared close the 5-minute
    /// candle is evaluated first and then the 15-minute candle; if both complete a signal it is one signal with
    /// both reasons (spec section 3.3). Candles must all be from one trading day.
    /// </summary>
    /// <param name="state">The underlying's state before these candles.</param>
    /// <param name="candles">Candles of this underlying that share one close time. Intervals other than 5 and 15 minutes are ignored.</param>
    /// <returns>The new state and any events.</returns>
    /// <exception cref="ArgumentException">The candles belong to another underlying or do not share a close time.</exception>
    public EngineStep OnCandlesClosed(UnderlyingState state, IReadOnlyList<Candle> candles)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(candles);

        if (candles.Count == 0)
        {
            return new EngineStep(state, []);
        }

        DateTimeOffset closeTime = candles[0].CloseTime;
        if (candles.Any(c => c.Instrument.Underlying != state.Underlying || c.CloseTime != closeTime))
        {
            throw new ArgumentException("Candles must belong to the state's underlying and share one close time.", nameof(candles));
        }

        var work = new Evaluation(state);
        foreach (Candle five in candles.Where(c => c.Interval == CandleInterval.FiveMinutes))
        {
            EvaluateFiveMinute(work, five);
        }

        foreach (Candle fifteen in candles.Where(c => c.Interval == CandleInterval.FifteenMinutes))
        {
            EvaluateFifteenMinute(work, fifteen);
        }

        ResolveCandidate(work);
        return new EngineStep(work.State, work.Events);
    }

    private void EvaluateFiveMinute(Evaluation work, Candle candle)
    {
        // Only 5-minute candles that start at or after the range end are considered (first one: 09:30-09:35),
        // and only while the entry window is open.
        if (!InSignalWindow(candle) || !Admit(work, candle, work.State.LastFiveMinStart))
        {
            return;
        }

        UnderlyingState state = work.State;
        OpeningRange range = state.Range!;

        // A missing 5-minute candle breaks "consecutive": restart counting rather than bridge the gap (spec section 2).
        if (state.LastFiveMinStart is { } last && candle.Start != last + CandleInterval.FiveMinutes.Length())
        {
            state = state with { Up = state.Up with { Count = 0 }, Down = state.Down with { Count = 0 } };
        }

        RangePosition position = range.Classify(candle.Close);
        state = state.With(Direction.Upside, Advance(state.Up, position == RangePosition.Above, position == RangePosition.Inside));
        state = state.With(Direction.Downside, Advance(state.Down, position == RangePosition.Below, position == RangePosition.Inside));
        work.State = state with { LastFiveMinStart = candle.Start };

        foreach (Direction direction in new[] { Direction.Upside, Direction.Downside })
        {
            DirectionState directional = work.State.Of(direction);
            if (directional.Armed && directional.Count >= _settings.ConfirmFiveMinCloses)
            {
                work.AddCandidate(direction, TriggerReason.FiveMinuteConfirmation, candle);
            }
        }
    }

    private void EvaluateFifteenMinute(Evaluation work, Candle candle)
    {
        TimeOnly start = Ist.TimeOf(candle.Start);
        if (start == _settings.RangeStart && Ist.TimeOf(candle.CloseTime) == _settings.RangeEnd)
        {
            FixRange(work, candle);
            return;
        }

        if (!_settings.AllowFifteenMinClose || !InSignalWindow(candle) || !Admit(work, candle, work.State.LastFifteenMinStart))
        {
            return;
        }

        work.State = work.State with { LastFifteenMinStart = candle.Start };
        RangePosition position = work.State.Range!.Classify(candle.Close);

        // A disarmed direction (after a skip) cannot signal on either path until re-armed by a 5-minute close inside.
        if (position == RangePosition.Above && work.State.Up.Armed)
        {
            work.AddCandidate(Direction.Upside, TriggerReason.FifteenMinuteClose, candle);
        }
        else if (position == RangePosition.Below && work.State.Down.Armed)
        {
            work.AddCandidate(Direction.Downside, TriggerReason.FifteenMinuteClose, candle);
        }
    }

    private static void FixRange(Evaluation work, Candle candle)
    {
        if (!Validate(work, candle) || IsOutOfOrder(work, candle, work.State.LastFifteenMinStart))
        {
            return;
        }

        var range = OpeningRange.FromCandle(candle);
        work.State = work.State with { Range = range, LastFifteenMinStart = candle.Start };
        work.Events.Add(new RangeFixed(work.State.Underlying, range, candle.CloseTime));
    }

    /// <summary>Applies one 5-minute close to one direction's counter and arming.</summary>
    /// <remarks>
    /// While armed, a close beyond the range extends the count and anything else resets it to 0. While disarmed
    /// (after a skip) nothing counts until a close inside the range re-arms the direction; "inside" includes a
    /// close exactly at H or L.
    /// </remarks>
    private static DirectionState Advance(DirectionState current, bool beyond, bool inside)
    {
        if (!current.Armed)
        {
            return inside ? DirectionState.Initial : current with { Count = 0 };
        }

        return beyond ? current with { Count = current.Count + 1 } : current with { Count = 0 };
    }

    private bool InSignalWindow(Candle candle) =>
        Ist.TimeOf(candle.Start) >= _settings.RangeEnd && Ist.TimeOf(candle.CloseTime) <= _settings.EntryCutoff;

    /// <summary>Runs the checks every considered candle must pass before it may change the state.</summary>
    private static bool Admit(Evaluation work, Candle candle, DateTimeOffset? lastStart) =>
        Validate(work, candle)
        && !IsOutOfOrder(work, candle, lastStart)
        && RangeKnown(work, candle);

    private static bool Validate(Evaluation work, Candle candle)
    {
        if (candle.Instrument.Kind != work.State.Underlying.SignalInstrument)
        {
            work.Events.Add(new CandleRejected(candle, RejectReason.WrongInstrument, "signals are read on the index or futures chart, not on options"));
            return false;
        }

        string? problem = CandleValidator.FindProblem(candle);
        if (problem is not null)
        {
            work.Events.Add(new CandleRejected(candle, RejectReason.InvalidCandle, problem));
            return false;
        }

        return true;
    }

    private static bool IsOutOfOrder(Evaluation work, Candle candle, DateTimeOffset? lastStart)
    {
        if (lastStart is { } last && candle.Start <= last)
        {
            work.Events.Add(new CandleRejected(candle, RejectReason.OutOfOrder, $"already processed a candle starting {Ist.ToIst(last):HH:mm}"));
            return true;
        }

        return false;
    }

    private static bool RangeKnown(Evaluation work, Candle candle)
    {
        if (work.State.Range is not null)
        {
            return true;
        }

        work.Events.Add(new CandleRejected(candle, RejectReason.RangeUnavailable, "the opening range candle has not been received"));
        return false;
    }

    private void ResolveCandidate(Evaluation work)
    {
        if (work.Candidate is not { } candidate)
        {
            return;
        }

        var signal = Signal.Create(
            work.State.Underlying,
            candidate.Direction,
            candidate.CompletedAt,
            candidate.EntryLevel,
            candidate.Reasons,
            work.State.Range!,
            _settings.TargetMultiples);

        RiskDecision decision = _riskFilter.Evaluate(signal, _settings);
        if (decision.IsAccepted)
        {
            work.Events.Add(new SignalAccepted(signal));
            return;
        }

        // Skipped: forget the count and disarm until a 5-minute close returns inside the range (spec section 3.4).
        work.State = work.State.With(candidate.Direction, new DirectionState(0, false));
        work.Events.Add(new SignalSkipped(signal, decision));
    }

    /// <summary>Mutable scratch space for one call; never escapes it, so the engine stays pure.</summary>
    private sealed class Evaluation(UnderlyingState state)
    {
        public UnderlyingState State { get; set; } = state;

        public List<DayEvent> Events { get; } = [];

        public Candidate? Candidate { get; private set; }

        /// <summary>
        /// Records that a path completed a signal. The first path (the 5-minute candle, evaluated first) fixes the
        /// direction and entry level; a later path in the same direction only adds its reason.
        /// </summary>
        public void AddCandidate(Direction direction, TriggerReason reason, Candle candle)
        {
            if (Candidate is null)
            {
                Candidate = new Candidate(direction, candle.CloseTime, candle.Close, [reason]);
            }
            else if (Candidate.Direction == direction && !Candidate.Reasons.Contains(reason))
            {
                Candidate.Reasons.Add(reason);
            }
        }
    }

    private sealed record Candidate(Direction Direction, DateTimeOffset CompletedAt, decimal EntryLevel, List<TriggerReason> Reasons);
}
