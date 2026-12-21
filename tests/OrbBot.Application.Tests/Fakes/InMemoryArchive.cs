using OrbBot.Core.Domain;
using OrbBot.Core.Ports;

namespace OrbBot.Application.Tests.Fakes;

/// <summary>Keeps months in memory and records every write.</summary>
internal sealed class InMemoryArchive : ICandleArchive
{
    public Dictionary<(InstrumentRef, CandleInterval, MonthRef), IReadOnlyList<Candle>> Months { get; } = [];

    public List<MonthRef> Writes { get; } = [];

    public bool HasMonth(InstrumentRef instrument, CandleInterval interval, MonthRef month) => Months.ContainsKey((instrument, interval, month));

    public Task WriteMonthAsync(InstrumentRef instrument, CandleInterval interval, MonthRef month, IReadOnlyList<Candle> candles, CancellationToken ct)
    {
        Months[(instrument, interval, month)] = candles;
        Writes.Add(month);
        return Task.CompletedTask;
    }
}
