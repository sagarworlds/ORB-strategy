using System.Globalization;
using OrbBot.Core.Domain;

namespace OrbBot.Application.Backtesting;

/// <summary>Results for one slice of the trades, such as a month or a weekday.</summary>
/// <param name="Label">The slice, such as <c>2026-12</c> or <c>Mon</c>.</param>
/// <param name="Trades">Trades in the slice.</param>
/// <param name="Wins">Trades that finished above zero R.</param>
/// <param name="TotalR">Sum of their results in R.</param>
public sealed record PeriodStats(string Label, int Trades, int Wins, decimal TotalR);

/// <summary>
/// Summary statistics of a backtest. A win is a trade that ends above zero R; a trade that ends at zero or below is a
/// loss. Trades that could not be resolved from the candles are not in here.
/// </summary>
/// <param name="Trades">Resolved trades.</param>
/// <param name="Wins">Trades above zero R.</param>
/// <param name="Losses">Trades at or below zero R.</param>
/// <param name="T1Exits">Trades that exited at T1.</param>
/// <param name="Stops">Trades that exited at the stop.</param>
/// <param name="TimeExits">Trades that exited at the time exit.</param>
/// <param name="OtherExits">Trades that exited any other way (T2, T3, kill switch, manual).</param>
/// <param name="WinRate">Wins divided by trades, from 0 to 1.</param>
/// <param name="AverageR">Mean result per trade in R.</param>
/// <param name="TotalR">Sum of results in R.</param>
/// <param name="MaxDrawdownR">The largest fall from a running peak of cumulative R, in R, trades taken in date order.</param>
/// <param name="LongestLosingStreak">The most losses in a row.</param>
/// <param name="ByMonth">Per calendar month, in date order.</param>
/// <param name="ByWeekday">Per weekday, Monday first.</param>
public sealed record BacktestStatistics(
    int Trades,
    int Wins,
    int Losses,
    int T1Exits,
    int Stops,
    int TimeExits,
    int OtherExits,
    decimal WinRate,
    decimal AverageR,
    decimal TotalR,
    decimal MaxDrawdownR,
    int LongestLosingStreak,
    IReadOnlyList<PeriodStats> ByMonth,
    IReadOnlyList<PeriodStats> ByWeekday)
{
    /// <summary>Computes the statistics.</summary>
    /// <param name="trades">Resolved trades in date order.</param>
    /// <returns>The statistics; all zero for no trades.</returns>
    public static BacktestStatistics From(IReadOnlyList<BacktestTrade> trades)
    {
        ArgumentNullException.ThrowIfNull(trades);

        int wins = trades.Count(t => t.ResultInR > 0);
        decimal total = trades.Sum(t => t.ResultInR);

        decimal running = 0, peak = 0, drawdown = 0;
        int streak = 0, longest = 0;
        foreach (BacktestTrade trade in trades)
        {
            running += trade.ResultInR;
            peak = Math.Max(peak, running);
            drawdown = Math.Max(drawdown, peak - running);

            streak = trade.ResultInR > 0 ? 0 : streak + 1;
            longest = Math.Max(longest, streak);
        }

        int t1 = trades.Count(t => t.ExitReason == ExitReason.T1);
        int stops = trades.Count(t => t.ExitReason == ExitReason.Stop);
        int time = trades.Count(t => t.ExitReason == ExitReason.Time);

        return new BacktestStatistics(
            trades.Count,
            wins,
            trades.Count - wins,
            t1,
            stops,
            time,
            trades.Count - t1 - stops - time,
            trades.Count == 0 ? 0m : (decimal)wins / trades.Count,
            trades.Count == 0 ? 0m : total / trades.Count,
            total,
            drawdown,
            longest,
            Slice(trades, t => MonthRef.Of(t.Date).ToString(), StringComparer.Ordinal),
            Slice(trades, t => WeekdayLabel(t.Date.DayOfWeek), Comparer<string>.Create((a, b) => WeekdayOrder(a).CompareTo(WeekdayOrder(b)))));
    }

    private static List<PeriodStats> Slice(IReadOnlyList<BacktestTrade> trades, Func<BacktestTrade, string> label, IComparer<string> order) =>
        trades.GroupBy(label)
            .OrderBy(g => g.Key, order)
            .Select(g => new PeriodStats(g.Key, g.Count(), g.Count(t => t.ResultInR > 0), g.Sum(t => t.ResultInR)))
            .ToList();

    private static string WeekdayLabel(DayOfWeek day) => day.ToString()[..3];

    private static int WeekdayOrder(string label) =>
        Array.IndexOf(["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"], label);

    /// <summary>Formats a ratio as a percentage with one decimal.</summary>
    /// <param name="ratio">A value from 0 to 1.</param>
    /// <returns>Text such as <c>55.6%</c>.</returns>
    public static string Percent(decimal ratio) =>
        (Math.Round(ratio * 100m, 1, MidpointRounding.AwayFromZero)).ToString("0.0", CultureInfo.InvariantCulture) + "%";
}
