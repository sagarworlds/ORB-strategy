using Microsoft.Extensions.Logging;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Time;

namespace OrbBot.Application.Downloading;

/// <summary>
/// Copies history from a provider into the archive, one month at a time, within the provider's limits. It can resume:
/// a month that is already stored in full is not fetched again, so an interrupted run continues where it stopped.
/// </summary>
public sealed class CandleDownloader
{
    private readonly ICandleSource _source;
    private readonly ICandleArchive _archive;
    private readonly TimeProvider _clock;
    private readonly ILogger<CandleDownloader> _logger;

    /// <summary>Creates a downloader.</summary>
    /// <param name="source">The provider to fetch from; it owns rate limiting and retries.</param>
    /// <param name="archive">Where months are stored.</param>
    /// <param name="clock">The clock, used to tell finished months from the current one.</param>
    /// <param name="logger">Logger.</param>
    public CandleDownloader(ICandleSource source, ICandleArchive archive, TimeProvider clock, ILogger<CandleDownloader> logger)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);
        _source = source;
        _archive = archive;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Downloads the months that cover a date range.</summary>
    /// <param name="request">What to download.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>What happened to each month. Months stored before a failure stay stored.</returns>
    /// <exception cref="MarketDataException">The provider or the archive failed.</exception>
    public async Task<DownloadSummary> DownloadAsync(DownloadRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.To < request.From)
        {
            throw new ArgumentException("The end date is before the start date.", nameof(request));
        }

        DateTimeOffset now = _clock.GetUtcNow();
        DateOnly today = Ist.DateOf(now);
        var results = new List<DownloadMonthResult>();

        foreach (MonthRef month in MonthRef.Between(request.From, request.To))
        {
            ct.ThrowIfCancellationRequested();
            results.Add(await DownloadMonthAsync(request, month, today, now, ct).ConfigureAwait(false));
        }

        return new DownloadSummary(results);
    }

    private async Task<DownloadMonthResult> DownloadMonthAsync(DownloadRequest request, MonthRef month, DateOnly today, DateTimeOffset now, CancellationToken ct)
    {
        if (month.FirstDay > today)
        {
            return new DownloadMonthResult(month, DownloadMonthOutcome.NotYetAvailable, 0);
        }

        // The unit is the whole month, so a stored file is always a complete month. A month still running is
        // never complete, so it is fetched again on every run.
        bool finished = month.LastDay < today;
        if (finished && !request.Force && _archive.HasMonth(request.Instrument, request.Interval, month))
        {
            _logger.LogInformation("{Month} already stored for {Underlying} {Interval}, skipping", month, request.Instrument.Underlying.Code, request.Interval);
            return new DownloadMonthResult(month, DownloadMonthOutcome.SkippedExisting, 0);
        }

        DateTimeOffset from = Ist.At(month.FirstDay, TimeOnly.MinValue);
        DateTimeOffset toExclusive = Ist.At((finished ? month.LastDay : today).AddDays(1), TimeOnly.MinValue);

        IReadOnlyList<Candle> fetched = await _source
            .GetCandlesAsync(request.Instrument, request.Interval, from, toExclusive, ct)
            .ConfigureAwait(false);

        // A candle that has not closed yet is still forming; storing it would feed a half-built bar to the engine.
        Candle[] closed = fetched.Where(c => c.CloseTime <= now).ToArray();
        if (closed.Length == 0)
        {
            _logger.LogWarning("No candles for {Underlying} {Interval} in {Month}", request.Instrument.Underlying.Code, request.Interval, month);
            return new DownloadMonthResult(month, DownloadMonthOutcome.NoData, 0);
        }

        await _archive.WriteMonthAsync(request.Instrument, request.Interval, month, closed, ct).ConfigureAwait(false);
        _logger.LogInformation("Stored {Count} candles for {Underlying} {Interval} {Month}", closed.Length, request.Instrument.Underlying.Code, request.Interval, month);
        return new DownloadMonthResult(month, DownloadMonthOutcome.Downloaded, closed.Length);
    }
}
