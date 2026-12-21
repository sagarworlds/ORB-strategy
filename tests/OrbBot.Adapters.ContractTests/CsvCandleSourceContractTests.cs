using OrbBot.Adapters.Csv;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;

namespace OrbBot.Adapters.ContractTests;

/// <summary>The CSV adapter against the shared source contract.</summary>
public sealed class CsvCandleSourceContractTests : CandleSourceContract, IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"orbbot-csv-{Guid.NewGuid():N}");

    protected override ICandleSource CreateSource(IReadOnlyList<Candle> seed)
    {
        var store = new CsvCandleStore(_directory);
        foreach (IGrouping<(InstrumentRef, CandleInterval, MonthRef), Candle> month in seed.GroupBy(c => (c.Instrument, c.Interval, MonthRef.Of(c.Start))))
        {
            store.WriteMonthAsync(month.Key.Item1, month.Key.Item2, month.Key.Item3, month.OrderBy(c => c.Start).ToList(), CancellationToken.None).GetAwaiter().GetResult();
        }

        return store;
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
