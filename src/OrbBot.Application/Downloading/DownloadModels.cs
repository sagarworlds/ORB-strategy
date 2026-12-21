using OrbBot.Core.Domain;

namespace OrbBot.Application.Downloading;

/// <summary>What to download.</summary>
/// <param name="Instrument">The instrument.</param>
/// <param name="Interval">The candle length.</param>
/// <param name="From">The first date, inclusive.</param>
/// <param name="To">The last date, inclusive.</param>
/// <param name="Force">Fetch months again even if they are already stored.</param>
public sealed record DownloadRequest(InstrumentRef Instrument, CandleInterval Interval, DateOnly From, DateOnly To, bool Force = false);

/// <summary>What happened to one month.</summary>
public enum DownloadMonthOutcome
{
    /// <summary>Fetched and stored.</summary>
    Downloaded,

    /// <summary>Already stored in full, so not fetched again (resume).</summary>
    SkippedExisting,

    /// <summary>The provider had no candles for the month, so nothing was stored.</summary>
    NoData,

    /// <summary>The month has not started yet.</summary>
    NotYetAvailable,
}

/// <summary>The result for one month.</summary>
/// <param name="Month">The month.</param>
/// <param name="Outcome">What happened.</param>
/// <param name="Candles">Candles stored.</param>
public sealed record DownloadMonthResult(MonthRef Month, DownloadMonthOutcome Outcome, int Candles);

/// <summary>The result of a download, month by month.</summary>
/// <param name="Months">One entry per month in the range.</param>
public sealed record DownloadSummary(IReadOnlyList<DownloadMonthResult> Months);
