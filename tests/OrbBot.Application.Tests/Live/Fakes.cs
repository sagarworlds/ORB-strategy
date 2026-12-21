using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Time;

namespace OrbBot.Application.Tests.Live;

/// <summary>Serves a day of candles as a live feed would: a candle is available once it has closed, and some can be held back or delayed.</summary>
internal sealed class ReplayCandleSource(TimeProvider clock, IEnumerable<Candle> candles) : ICandleSource
{
    private readonly List<Candle> _candles = candles.ToList();

    public HashSet<(string Code, CandleInterval Interval, string StartHm)> Withheld { get; } = [];

    public Func<int, Exception?>? FailOnCall { get; set; }

    /// <summary>Makes the source behave badly: it hands out candles that have not closed yet.</summary>
    public bool IncludeForming { get; set; }

    public int Calls { get; private set; }

    public Task<IReadOnlyList<Candle>> GetCandlesAsync(InstrumentRef instrument, CandleInterval interval, DateTimeOffset fromInclusive, DateTimeOffset toExclusive, CancellationToken ct)
    {
        Calls++;
        if (FailOnCall?.Invoke(Calls) is { } failure)
        {
            throw failure;
        }

        DateTimeOffset now = clock.GetUtcNow();
        IReadOnlyList<Candle> result = _candles
            .Where(c => c.Instrument == instrument && c.Interval == interval && c.Start >= fromInclusive && c.Start < toExclusive)
            .Where(c => IncludeForming || c.CloseTime <= now)
            .Where(c => !Withheld.Contains((c.Instrument.Underlying.Code, c.Interval, Ist.TimeOf(c.Start).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture))))
            .OrderBy(c => c.Start)
            .ToList();
        return Task.FromResult(result);
    }
}

/// <summary>Index and option prices from a script of time to price.</summary>
internal sealed class ScriptedQuotes(TimeProvider clock, Func<DateTimeOffset, decimal> index) : IQuoteSource
{
    public Func<DateTimeOffset, bool>? IndexDown { get; set; }

    public Func<InstrumentRef, Quote>? OptionQuote { get; set; }

    public int IndexCalls { get; private set; }

    public Task<Quote> GetQuoteAsync(InstrumentRef instrument, CancellationToken ct)
    {
        DateTimeOffset now = clock.GetUtcNow();
        if (instrument.Kind == InstrumentKind.Index)
        {
            IndexCalls++;
            if (IndexDown?.Invoke(now) == true)
            {
                throw new MarketDataException(MarketDataFailure.Unavailable, "feed down");
            }

            return Task.FromResult(new Quote(instrument, index(now), now));
        }

        if (OptionQuote is null)
        {
            throw new MarketDataException(MarketDataFailure.ProviderError, "no option quote");
        }

        return Task.FromResult(OptionQuote(instrument));
    }
}

internal sealed class FakeCatalog : IInstrumentCatalog
{
    public bool Fail { get; set; }

    public Task<DateOnly> GetNearestExpiryAsync(Underlying underlying, DateOnly tradeDate, CancellationToken ct) =>
        Fail ? throw new MarketDataException(MarketDataFailure.Unavailable, "catalog down") : Task.FromResult(new DateOnly(2026, 12, 29));

    public Task<IReadOnlyList<decimal>> GetStrikesAsync(Underlying underlying, DateOnly expiry, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<decimal>>(Enumerable.Range(0, 41).Select(i => 25_000m + (i * 50m)).ToList());

    /// <summary>When true the catalog cannot give a contract, as the Fyers option chain cannot.</summary>
    public bool ContractUnavailable { get; set; }

    public int LotSize { get; set; } = 75;

    public decimal TickSize { get; set; } = 0.05m;

    public Task<Contract> GetContractAsync(InstrumentRef instrument, CancellationToken ct) =>
        ContractUnavailable
            ? throw new MarketDataException(MarketDataFailure.InvalidRequest, "no lot size in the catalog")
            : Task.FromResult(new Contract(instrument, LotSize, TickSize));
}

internal sealed class RecordingNotifier(TimeProvider? clock = null) : INotifier
{
    private int _failuresLeft;

    public List<Notification> Sent { get; } = [];

    public List<DateTimeOffset> Times { get; } = [];

    public void FailNext(int count) => _failuresLeft = count;

    public Func<Notification, bool>? FailWhen { get; set; }

    public Task SendAsync(Notification message, CancellationToken ct)
    {
        if (_failuresLeft > 0)
        {
            _failuresLeft--;
            throw new NotificationException("channel down");
        }

        if (FailWhen?.Invoke(message) == true)
        {
            throw new NotificationException("channel rejects this message");
        }

        Sent.Add(message);
        Times.Add(clock?.GetUtcNow() ?? default);
        return Task.CompletedTask;
    }

    public IEnumerable<string> Texts(NotificationKind kind) => Sent.Where(m => m.Kind == kind).Select(m => m.Text);
}

internal sealed class InMemoryJournal : ITradeJournal
{
    private readonly List<JournalEntry> _entries = [];

    public IReadOnlyList<JournalEntry> All => _entries;

    public Task<bool> AppendAsync(JournalEntry entry, CancellationToken ct)
    {
        if (entry.Key is not null && _entries.Any(e => e.Key == entry.Key))
        {
            return Task.FromResult(false);
        }

        _entries.Add(entry);
        return Task.FromResult(true);
    }

    public Task<bool> HasKeyAsync(string key, CancellationToken ct) => Task.FromResult(_entries.Any(e => e.Key == key));

    public Task<IReadOnlyList<JournalEntry>> ReadDayAsync(DateOnly day, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<JournalEntry>>(_entries.Where(e => e.Day == day).ToList());

    public Task<IReadOnlyList<JournalEntry>> ReadMonthAsync(MonthRef month, JournalKind kind, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<JournalEntry>>(_entries.Where(e => e.Kind == kind && MonthRef.Of(e.Day) == month).ToList());

    public IEnumerable<JournalEntry> Of(JournalKind kind) => _entries.Where(e => e.Kind == kind);
}

internal sealed class FakeKillSwitch : IKillSwitch
{
    public bool IsTriggered { get; private set; }

    public bool StopFilePresent { get; set; }

    public void Trigger(string reason) => IsTriggered = true;

    public bool Reset()
    {
        IsTriggered = StopFilePresent;
        return !IsTriggered;
    }
}

internal sealed class FakeSession(TimeProvider clock, string name = "Fyers") : IBrokerSession
{
    public string ProviderName => name;

    public DateTimeOffset? ReadyFrom { get; set; }

    public bool LoginCompleted { get; private set; }

    public Task<SessionStatus> GetStatusAsync(CancellationToken ct)
    {
        bool ready = LoginCompleted || ReadyFrom is null || clock.GetUtcNow() >= ReadyFrom;
        return Task.FromResult<SessionStatus>(ready ? new SessionReady() : new SessionNeedsLogin(new Uri("https://example.invalid/login")));
    }

    public Task<SessionStatus> CompleteLoginAsync(string callbackPayload, CancellationToken ct)
    {
        LoginCompleted = callbackPayload == "good-code";
        return Task.FromResult<SessionStatus>(LoginCompleted ? new SessionReady() : new SessionError("bad code"));
    }
}
