using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Time;

namespace OrbBot.Adapters.Csv;

/// <summary>
/// Reads and writes candles as monthly CSV files under one folder. It replays candles for backtests and replay tests
/// (as an <see cref="ICandleSource"/>) and holds what the downloader fetched (as an <see cref="ICandleArchive"/>).
/// A month file is written to a temporary name and renamed when complete, so a file that exists is a whole month.
/// </summary>
public sealed class CsvCandleStore : ICandleSource, ICandleArchive
{
    private readonly string _root;

    /// <summary>Creates a store.</summary>
    /// <param name="rootDirectory">The folder that holds the candle files; created on first write.</param>
    public CsvCandleStore(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        _root = rootDirectory;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Candle>> GetCandlesAsync(
        InstrumentRef instrument,
        CandleInterval interval,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        if (toExclusive <= fromInclusive)
        {
            return [];
        }

        var result = new List<Candle>();
        DateOnly lastDay = Ist.DateOf(toExclusive - TimeSpan.FromTicks(1));
        foreach (MonthRef month in MonthRef.Between(Ist.DateOf(fromInclusive), lastDay))
        {
            string path = PathFor(instrument, interval, month);
            if (!File.Exists(path))
            {
                continue;
            }

            IReadOnlyList<Candle> candles = await ReadFileAsync(path, instrument, interval, ct).ConfigureAwait(false);
            result.AddRange(candles.Where(c => c.Start >= fromInclusive && c.Start < toExclusive));
        }

        return result;
    }

    /// <inheritdoc />
    public bool HasMonth(InstrumentRef instrument, CandleInterval interval, MonthRef month) =>
        File.Exists(PathFor(instrument, interval, month));

    /// <inheritdoc />
    public async Task WriteMonthAsync(InstrumentRef instrument, CandleInterval interval, MonthRef month, IReadOnlyList<Candle> candles, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(candles);
        string path = PathFor(instrument, interval, month);
        EnsureTrustworthy(path, instrument, interval, month, candles);

        string temporary = path + ".tmp";
        try
        {
            Directory.CreateDirectory(_root);
            string[] lines = [CsvCandleFormat.Header, .. candles.Select(CsvCandleFormat.Format)];
            await File.WriteAllLinesAsync(temporary, lines, ct).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new MarketDataException(MarketDataFailure.Unavailable, $"Cannot write '{path}': {ex.Message}", ex);
        }
    }

    private string PathFor(InstrumentRef instrument, CandleInterval interval, MonthRef month) =>
        Path.Combine(_root, CsvLayout.FileName(instrument, interval, month));

    private static async Task<IReadOnlyList<Candle>> ReadFileAsync(string path, InstrumentRef instrument, CandleInterval interval, CancellationToken ct)
    {
        string[] lines;
        try
        {
            lines = await File.ReadAllLinesAsync(path, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new MarketDataException(MarketDataFailure.Unavailable, $"Cannot read '{path}': {ex.Message}", ex);
        }

        if (lines.Length == 0 || lines[0].Trim() != CsvCandleFormat.Header)
        {
            throw new MarketDataException(MarketDataFailure.DataCorrupt, $"'{path}' must start with the header '{CsvCandleFormat.Header}'.");
        }

        var candles = new List<Candle>(lines.Length - 1);
        for (int i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i]))
            {
                continue;
            }

            if (!CsvCandleFormat.TryParse(lines[i], instrument, interval, out Candle? candle, out string? error))
            {
                throw new MarketDataException(MarketDataFailure.DataCorrupt, $"'{path}' line {i + 1}: {error}.");
            }

            string? problem = CandleValidator.FindProblem(candle!) ?? OrderProblem(candles, candle!);
            if (problem is not null)
            {
                throw new MarketDataException(MarketDataFailure.DataCorrupt, $"'{path}' line {i + 1}: {problem}.");
            }

            candles.Add(candle!);
        }

        return candles;
    }

    private static string? OrderProblem(List<Candle> previous, Candle next) =>
        previous.Count > 0 && next.Start <= previous[^1].Start ? "candles must be strictly ascending with no duplicates" : null;

    private static void EnsureTrustworthy(string path, InstrumentRef instrument, CandleInterval interval, MonthRef month, IReadOnlyList<Candle> candles)
    {
        for (int i = 0; i < candles.Count; i++)
        {
            Candle candle = candles[i];
            string? problem = candle.Instrument != instrument || candle.Interval != interval ? "candle is for another instrument or interval"
                : MonthRef.Of(candle.Start) != month ? $"candle {Ist.ToIst(candle.Start):yyyy-MM-dd HH:mm} is outside {month}"
                : CandleValidator.FindProblem(candle) ?? (i > 0 ? OrderProblem([candles[i - 1]], candle) : null);

            if (problem is not null)
            {
                throw new MarketDataException(MarketDataFailure.DataCorrupt, $"Refusing to write '{path}': candle {i + 1}: {problem}.");
            }
        }
    }
}
