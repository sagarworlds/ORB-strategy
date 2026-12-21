using OrbBot.Core.Domain;
using OrbBot.Core.Ports;

namespace OrbBot.Application.Tests.Fakes;

/// <summary>Serves a fixed list of candles and records the windows asked for.</summary>
internal sealed class InMemoryCandleSource(IEnumerable<Candle> candles) : ICandleSource
{
    private readonly List<Candle> _candles = candles.ToList();

    public List<(InstrumentRef Instrument, CandleInterval Interval, DateTimeOffset From, DateTimeOffset To)> Requests { get; } = [];

    public Func<int, Exception?>? FailOnRequest { get; set; }

    public Task<IReadOnlyList<Candle>> GetCandlesAsync(InstrumentRef instrument, CandleInterval interval, DateTimeOffset fromInclusive, DateTimeOffset toExclusive, CancellationToken ct)
    {
        Requests.Add((instrument, interval, fromInclusive, toExclusive));
        if (FailOnRequest?.Invoke(Requests.Count) is { } failure)
        {
            throw failure;
        }

        IReadOnlyList<Candle> result = _candles
            .Where(c => c.Instrument == instrument && c.Interval == interval && c.Start >= fromInclusive && c.Start < toExclusive)
            .OrderBy(c => c.Start)
            .ToList();
        return Task.FromResult(result);
    }
}
