using OrbBot.Application.Live;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;

namespace OrbBot.Application.Execution;

/// <summary>A closed alert-trade result with the day it happened.</summary>
/// <param name="Day">The trading date.</param>
/// <param name="Trade">The trade.</param>
public sealed record DatedTrade(DateOnly Day, ClosedTrade Trade);

/// <summary>A closed paper trade result with the day it happened.</summary>
/// <param name="Day">The trading date.</param>
/// <param name="Result">The rupee result.</param>
public sealed record DatedPaperTrade(DateOnly Day, PaperResult Result);

/// <summary>
/// Reads closed trades back from the journal for a span of dates. The journal is the one source of truth for results, so
/// a restart or a month change never loses what summaries report.
/// </summary>
public sealed class PerformanceReader
{
    private readonly ITradeJournal _journal;

    /// <summary>Creates the reader.</summary>
    /// <param name="journal">The journal.</param>
    public PerformanceReader(ITradeJournal journal)
    {
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
    }

    /// <summary>Reads closed trades, in R, between two dates inclusive.</summary>
    /// <param name="from">First date.</param>
    /// <param name="to">Last date.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The trades in date order.</returns>
    /// <exception cref="JournalException">The journal could not be read.</exception>
    public async Task<IReadOnlyList<DatedTrade>> TradesAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        IReadOnlyList<JournalEntry> entries = await ReadAsync(from, to, JournalKind.TradeClosed, ct).ConfigureAwait(false);
        return entries.Select(e => new DatedTrade(e.Day, JournalJson.Deserialize<ClosedTrade>(e.PayloadJson!))).ToArray();
    }

    /// <summary>Reads closed paper trades, in rupees, between two dates inclusive.</summary>
    /// <param name="from">First date.</param>
    /// <param name="to">Last date.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The trades in date order.</returns>
    /// <exception cref="JournalException">The journal could not be read.</exception>
    public async Task<IReadOnlyList<DatedPaperTrade>> PaperTradesAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        IReadOnlyList<JournalEntry> entries = await ReadAsync(from, to, JournalKind.PaperTradeClosed, ct).ConfigureAwait(false);
        return entries.Select(e => new DatedPaperTrade(e.Day, JournalJson.Deserialize<PaperResult>(e.PayloadJson!))).ToArray();
    }

    private async Task<IReadOnlyList<JournalEntry>> ReadAsync(DateOnly from, DateOnly to, JournalKind kind, CancellationToken ct)
    {
        var all = new List<JournalEntry>();
        for (MonthRef month = MonthRef.Of(from); month.CompareTo(MonthRef.Of(to)) <= 0; month = Next(month))
        {
            all.AddRange(await _journal.ReadMonthAsync(month, kind, ct).ConfigureAwait(false));
        }

        return all.Where(e => e.PayloadJson is not null && e.Day >= from && e.Day <= to).OrderBy(e => e.Day).ToArray();
    }

    private static MonthRef Next(MonthRef month) => MonthRef.Of(month.LastDay.AddDays(1));
}
