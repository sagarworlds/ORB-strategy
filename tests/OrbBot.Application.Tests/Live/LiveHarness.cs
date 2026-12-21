using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using OrbBot.Application.Backtesting;
using OrbBot.Application.Live;
using OrbBot.Application.Tests.Fakes;
using OrbBot.Core.Domain;
using OrbBot.Core.Engines;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;
using OrbBot.Core.Time;

namespace OrbBot.Application.Tests.Live;

/// <summary>Builds NIFTY days of candles for live tests. Range: L 25,800, H 25,880 (M 25,840).</summary>
internal static class LiveDay
{
    public static readonly DateOnly Date = Days.Tuesday;

    public static readonly OrbSettings NiftyOnly = new() { Underlyings = [new UnderlyingSetting(Underlying.Nifty)] };

    private static string Hm(DateTimeOffset t) => Ist.TimeOf(t).ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>A full session. Five-minute closes default to inside the range; overrides replace single candles by start time.</summary>
    public static List<Candle> Nifty(IReadOnlyDictionary<string, decimal>? fiveOverrides = null, Func<DateTimeOffset, decimal>? minutePrice = null, Underlying? underlying = null)
    {
        Underlying u = underlying ?? Underlying.Nifty;
        var candles = new List<Candle> { Days.Range(u, Date, 25_880m, 25_800m) };

        for (DateTimeOffset t = Ist.At(Date, new TimeOnly(9, 30)); t < Ist.At(Date, new TimeOnly(15, 30)); t += TimeSpan.FromMinutes(5))
        {
            decimal close = fiveOverrides is not null && fiveOverrides.TryGetValue(Hm(t), out decimal v) ? v : 25_860m;
            candles.Add(Days.Five(u, Date, Hm(t), close));
        }

        for (DateTimeOffset t = Ist.At(Date, new TimeOnly(9, 30)); t < Ist.At(Date, new TimeOnly(15, 30)); t += TimeSpan.FromMinutes(15))
        {
            candles.Add(Days.Candle(u, CandleInterval.FifteenMinutes, Date, Hm(t), 25_860m, 25_860m, 25_860m, 25_860m));
        }

        if (minutePrice is not null)
        {
            for (DateTimeOffset t = Ist.At(Date, new TimeOnly(9, 40)); t <= Ist.At(Date, new TimeOnly(15, 14)); t += TimeSpan.FromMinutes(1))
            {
                decimal p = minutePrice(t);
                candles.Add(Days.Candle(u, CandleInterval.OneMinute, Date, Hm(t), p, p, p, p));
            }
        }

        return candles;
    }

    /// <summary>Two closes above H complete the worked-example signal at 09:40.</summary>
    public static Dictionary<string, decimal> SignalAt0940() => new() { ["09:30"] = 25_890m, ["09:35"] = 25_900m };

    /// <summary>Price script: entry level until a moment, then another level; after the last step it stays.</summary>
    public static Func<DateTimeOffset, decimal> Steps(params (string Hm, decimal Price)[] steps) => t =>
    {
        decimal price = 25_900m;
        foreach ((string hm, decimal p) in steps)
        {
            if (t >= Ist.At(Date, TimeOnly.Parse(hm, CultureInfo.InvariantCulture)))
            {
                price = p;
            }
        }

        return price;
    };
}

/// <summary>Everything a live session needs, over fakes. Calling <see cref="NewSession"/> again builds fresh collaborators on the same journal, which is what a restart is.</summary>
internal sealed class LiveHarness
{
    public LiveHarness(IEnumerable<Candle> candles, Func<DateTimeOffset, decimal>? price = null, string startAt = "08:55", OrbSettings? settings = null, LiveOptions? options = null)
    {
        Clock = new JumpingClock(Ist.At(LiveDay.Date, TimeOnly.Parse(startAt, CultureInfo.InvariantCulture)));
        Candles = new ReplayCandleSource(Clock, candles);
        Quotes = new ScriptedQuotes(Clock, price ?? LiveDay.Steps())
        {
            OptionQuote = i => new Quote(i, 182.50m, Clock.GetUtcNow(), 0.65m),
        };
        Notifier = new RecordingNotifier(Clock);
        Settings = settings ?? LiveDay.NiftyOnly;
        Options = options ?? new LiveOptions { DataProviderName = "Fyers", OrdersLabel = "off" };
        Sessions = [new FakeSession(Clock)];
    }

    public JumpingClock Clock { get; }

    public ReplayCandleSource Candles { get; }

    public ScriptedQuotes Quotes { get; }

    public FakeCatalog Catalog { get; } = new();

    public RecordingNotifier Notifier { get; }

    public InMemoryJournal Journal { get; } = new();

    public FakeKillSwitch Kill { get; } = new();

    public SessionSnapshot Snapshot { get; } = new();

    public List<FakeSession> Sessions { get; }

    public OrbSettings Settings { get; }

    public LiveOptions Options { get; }

    public SessionGate? LastGate { get; private set; }

    public LiveSession NewSession(ITradingCalendar? calendar = null)
    {
        var journal = new JournalWriter(Journal, Clock);
        var alerts = new AlertService(Notifier, journal, Clock, Options, NullLogger<AlertService>.Instance);
        var failures = new FailureTracker(Options, alerts);
        var fetcher = new CandleFetcher(Candles, Clock, Options, failures, NullLogger<CandleFetcher>.Instance);
        LastGate = new SessionGate([.. Sessions], alerts, Clock, Options, NullLogger<SessionGate>.Instance);
        var planner = new OptionPlanner(Catalog, Quotes, Settings, NullLogger<OptionPlanner>.Instance);
        var exit = new ExitEngine(Settings);
        var monitor = new TradeMonitor(Quotes, exit, journal, alerts, failures, Clock, Options, NullLogger<TradeMonitor>.Instance);
        var day = new DayEngine(Settings, new OrbSignalEngine(Settings, new RiskFilter()));

        return new LiveSession(Settings, Options, day, calendar ?? new FixedCalendar(), fetcher, LastGate, planner, monitor, alerts, journal, Kill, Snapshot, Clock, NullLogger<LiveSession>.Instance);
    }

    public CommandProcessor NewCommands() =>
        new(Snapshot, Kill, [.. Sessions], LastGate!, Notifier, new JournalWriter(Journal, Clock), Clock, Settings, NullLogger<CommandProcessor>.Instance);

    /// <summary>Runs a whole day to the summary.</summary>
    public Task RunDayAsync(LiveSession? session = null, CancellationToken ct = default) =>
        Clock.RunAsync((session ?? NewSession()).RunDayAsync(LiveDay.Date, ct));

    public IEnumerable<string> Texts(NotificationKind kind) => Notifier.Texts(kind);

    public ClosedTrade? ClosedTrade() =>
        Journal.Of(JournalKind.TradeClosed).Select(e => JournalJson.Deserialize<ClosedTrade>(e.PayloadJson!)).SingleOrDefault();

    public T Payload<T>(JournalKind kind) => JournalJson.Deserialize<T>(Journal.Of(kind).Single().PayloadJson!);

    /// <summary>The same day through the backtester, on 1-minute candles, for comparison.</summary>
    public static async Task<BacktestResult> BacktestAsync(IEnumerable<Candle> dayCandles, OrbSettings settings)
    {
        var runner = new BacktestRunner(new InMemoryCandleSource(dayCandles), new FixedCalendar(), settings, NullLogger<BacktestRunner>.Instance);
        return await runner.RunAsync(new BacktestRequest(LiveDay.Date, LiveDay.Date), CancellationToken.None);
    }
}
