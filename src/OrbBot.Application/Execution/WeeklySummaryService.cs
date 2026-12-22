using System.Globalization;
using OrbBot.Application.Live;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Time;

namespace OrbBot.Application.Execution;

/// <summary>
/// Sends the weekly summary on the last trading day of the ISO week (Monday to Sunday). "Last trading day" is judged by
/// the calendar for the enabled exchanges, so a holiday Friday moves the summary to Thursday. The journal key makes it
/// once per week even across restarts.
/// </summary>
public sealed class WeeklySummaryService
{
    private readonly PerformanceReader _reader;
    private readonly ITradingCalendar _calendar;
    private readonly IReadOnlyList<Exchange> _exchanges;
    private readonly JournalWriter _journal;
    private readonly AlertService _alerts;
    private readonly TradingMode? _trading;

    /// <summary>Creates the service.</summary>
    /// <param name="reader">Reads the week's results.</param>
    /// <param name="calendar">The trading calendar.</param>
    /// <param name="exchanges">The exchanges of the enabled underlyings.</param>
    /// <param name="journal">The journal writer.</param>
    /// <param name="alerts">Message delivery.</param>
    /// <param name="trading">Paper or live, so rupee results are included; null in alerts-only mode.</param>
    public WeeklySummaryService(
        PerformanceReader reader,
        ITradingCalendar calendar,
        IReadOnlyList<Exchange> exchanges,
        JournalWriter journal,
        AlertService alerts,
        TradingMode? trading)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _calendar = calendar ?? throw new ArgumentNullException(nameof(calendar));
        _exchanges = exchanges ?? throw new ArgumentNullException(nameof(exchanges));
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        _alerts = alerts ?? throw new ArgumentNullException(nameof(alerts));
        _trading = trading;
    }

    /// <summary>Checks whether a date is the last trading day of its week.</summary>
    /// <param name="day">The date.</param>
    /// <returns>True when no later day of the same ISO week is a trading day.</returns>
    public bool IsLastTradingDayOfWeek(DateOnly day)
    {
        DateOnly sunday = WeekStart(day).AddDays(6);
        for (DateOnly d = day.AddDays(1); d <= sunday; d = d.AddDays(1))
        {
            if (_exchanges.Any(x => _calendar.IsTradingDay(x, d)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Sends the week's summary if <paramref name="day"/> is the week's last trading day, and never twice.</summary>
    /// <param name="day">Today.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that completes when the summary has been sent or was not due.</returns>
    /// <exception cref="JournalException">The journal could not be read or written.</exception>
    public async Task SendIfDueAsync(DateOnly day, CancellationToken ct)
    {
        if (!IsLastTradingDayOfWeek(day))
        {
            return;
        }

        DateOnly monday = WeekStart(day);
        DateOnly sunday = monday.AddDays(6);
        IReadOnlyList<DatedTrade> trades = await _reader.TradesAsync(monday, sunday, ct).ConfigureAwait(false);
        IReadOnlyList<DatedRupeeTrade> orders = _trading is null
            ? []
            : await _reader.RupeeTradesAsync(_trading, monday, sunday, ct).ConfigureAwait(false);

        string key = $"weekly:{ISOWeek.GetYear(day)}-W{ISOWeek.GetWeekOfYear(day):00}";
        string text = Compose(monday, day, trades, orders, _trading);
        await _journal.WriteAsync(day, JournalKind.DaySummary, key, text.Split('\n')[0], null, ct).ConfigureAwait(false);
        await _alerts.SendOnceAsync(day, key, new Notification(NotificationKind.Summary, text), ct).ConfigureAwait(false);
    }

    /// <summary>Builds the weekly message.</summary>
    /// <param name="monday">The week's Monday.</param>
    /// <param name="lastDay">The week's last trading day.</param>
    /// <param name="trades">The week's closed trades, in R.</param>
    /// <param name="orders">The week's paper or live trades.</param>
    /// <param name="trading">Paper or live to add the rupee line; null to leave it out.</param>
    /// <returns>The text.</returns>
    public static string Compose(DateOnly monday, DateOnly lastDay, IReadOnlyList<DatedTrade> trades, IReadOnlyList<DatedRupeeTrade> orders, TradingMode? trading)
    {
        ArgumentNullException.ThrowIfNull(trades);
        ArgumentNullException.ThrowIfNull(orders);
        int wins = trades.Count(t => t.Trade.ResultInR > 0);
        string header = $"Week {ISOWeek.GetWeekOfYear(monday)} ({AlertComposer.Day(monday)} to {AlertComposer.Day(lastDay)})";
        string line = $"{header} · {trades.Count} {(trades.Count == 1 ? "trade" : "trades")} · {wins} W / {trades.Count - wins} L · {AlertComposer.R(trades.Sum(t => t.Trade.ResultInR))}";
        if (trading is null)
        {
            return line;
        }

        decimal gross = orders.Sum(p => p.Result.GrossRupees);
        decimal costs = orders.Sum(p => p.Result.CostRupees);
        decimal net = orders.Sum(p => p.Result.NetRupees);
        return $"{line}\n{trading.Title}: {orders.Count} {(orders.Count == 1 ? "trade" : "trades")} · {OrderComposer.Rupees(net)} net (gross {OrderComposer.Rupees(gross)}, costs Rs {IndianNumber.Format(costs)})";
    }

    private static DateOnly WeekStart(DateOnly day) => DateOnly.FromDateTime(ISOWeek.ToDateTime(ISOWeek.GetYear(day), ISOWeek.GetWeekOfYear(day), DayOfWeek.Monday));
}
