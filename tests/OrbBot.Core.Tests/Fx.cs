using System.Globalization;
using OrbBot.Core.Domain;
using OrbBot.Core.Engines;
using OrbBot.Core.Settings;
using OrbBot.Core.Time;

namespace OrbBot.Core.Tests;

/// <summary>Shared builders. The default range is the spec's worked example: L 25,800, H 25,880, so M 25,840.</summary>
internal static class Fx
{
    /// <summary>A Tuesday (22 December 2026).</summary>
    public static readonly DateOnly Day = new(2026, 12, 22);

    public static readonly OpeningRange Worked = new(25_880m, 25_800m);

    public static readonly decimal[] Multiples = [1m, 2m, 3m];

    public static DateTimeOffset At(string hhmm) => Ist.At(Day, TimeOnly.Parse(hhmm, CultureInfo.InvariantCulture));

    public static InstrumentRef Spot(Underlying? underlying = null) => InstrumentRef.Spot(underlying ?? Underlying.Nifty);

    private static Candle Make(Underlying? u, CandleInterval interval, string start, decimal close, decimal? high, decimal? low) =>
        new(Spot(u), interval, At(start), close, Math.Max(close, high ?? close), Math.Min(close, low ?? close), close);

    /// <summary>A 5-minute candle that starts at <paramref name="start"/> and opens at its close unless wicks are given.</summary>
    public static Candle Five(string start, decimal close, decimal? high = null, decimal? low = null, Underlying? u = null) =>
        Make(u, CandleInterval.FiveMinutes, start, close, high, low);

    /// <summary>A 15-minute candle.</summary>
    public static Candle Fifteen(string start, decimal close, decimal? high = null, decimal? low = null, Underlying? u = null) =>
        Make(u, CandleInterval.FifteenMinutes, start, close, high, low);

    /// <summary>The 09:15-09:30 candle that fixes the range.</summary>
    public static Candle RangeCandle(decimal high, decimal low, Underlying? u = null) =>
        new(Spot(u), CandleInterval.FifteenMinutes, At("09:15"), low, high, low, high);

    /// <summary>A 1-minute candle for exit simulation.</summary>
    public static Candle One(string start, decimal open, decimal high, decimal low, decimal close, Underlying? u = null) =>
        new(Spot(u), CandleInterval.OneMinute, At(start), open, high, low, close);

    /// <summary>5-minute candles closing inside the worked range, from the first start to the last start inclusive.</summary>
    public static IEnumerable<Candle> InsideFives(string firstStart, string lastStart, decimal close = 25_860m, Underlying? u = null)
    {
        for (DateTimeOffset t = At(firstStart); t <= At(lastStart); t += TimeSpan.FromMinutes(5))
        {
            yield return Five(Ist.TimeOf(t).ToString("HH:mm", CultureInfo.InvariantCulture), close, u: u);
        }
    }

    public static Signal UpSignal(decimal entry = 25_900m) =>
        Signal.Create(Underlying.Nifty, Direction.Upside, At("09:40"), entry, [TriggerReason.FiveMinuteConfirmation], Worked, Multiples);

    public static Signal DownSignal(decimal entry = 25_780m) =>
        Signal.Create(Underlying.Nifty, Direction.Downside, At("09:40"), entry, [TriggerReason.FiveMinuteConfirmation], Worked, Multiples);
}

/// <summary>Drives <see cref="OrbSignalEngine"/> for one underlying, grouping candles by close time like the orchestrator does.</summary>
internal sealed class SignalRunner
{
    private readonly OrbSignalEngine _engine;

    public SignalRunner(OrbSettings? settings = null, Underlying? underlying = null)
    {
        OrbSettings s = settings ?? new OrbSettings();
        _engine = new OrbSignalEngine(s, new RiskFilter());
        State = UnderlyingState.Initial(underlying ?? Underlying.Nifty);
    }

    public UnderlyingState State { get; private set; }

    public List<DayEvent> Events { get; } = [];

    public Signal? Accepted => Events.OfType<SignalAccepted>().SingleOrDefault()?.Signal;

    public SignalRunner Feed(IEnumerable<Candle> candles)
    {
        foreach (IGrouping<DateTimeOffset, Candle> group in candles.GroupBy(c => c.CloseTime).OrderBy(g => g.Key))
        {
            EngineStep step = _engine.OnCandlesClosed(State, group.ToList());
            State = step.State;
            Events.AddRange(step.Events);
        }

        return this;
    }

    public SignalRunner Feed(params Candle[] candles) => Feed((IEnumerable<Candle>)candles);

    /// <summary>Feeds the worked-example range candle first.</summary>
    public SignalRunner WithRange(decimal high = 25_880m, decimal low = 25_800m) => Feed(Fx.RangeCandle(high, low));
}
