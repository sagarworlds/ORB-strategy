using OrbBot.Application.Backtesting;
using OrbBot.Core.Domain;

namespace OrbBot.Application.Tests;

/// <summary>Spec section 6 report figures: win rate, average and total R, drawdown, losing streak, by month and weekday.</summary>
public sealed class BacktestStatisticsTests
{
    private static BacktestTrade Trade(DateOnly date, decimal resultR, ExitReason reason = ExitReason.T1)
    {
        var signal = Signal.Create(Underlying.Nifty, Direction.Upside, new DateTimeOffset(date.Year, date.Month, date.Day, 9, 40, 0, TimeSpan.FromHours(5.5)), 25_900m, [], new OpeningRange(25_880m, 25_800m), [1m, 2m, 3m]);
        return new BacktestTrade(date, signal, 1, reason, signal.CompletedAt.AddHours(1), 25_960m, resultR, ExitGranularity.OneMinute);
    }

    [Fact]
    public void No_trades_gives_zeroes_not_a_divide_by_zero()
    {
        BacktestStatistics stats = BacktestStatistics.From([]);

        Assert.Equal(0, stats.Trades);
        Assert.Equal(0m, stats.WinRate);
        Assert.Equal(0m, stats.AverageR);
        Assert.Equal(0m, stats.MaxDrawdownR);
        Assert.Empty(stats.ByMonth);
    }

    [Fact]
    public void Counts_rates_and_totals_follow_the_trades()
    {
        BacktestTrade[] trades =
        [
            Trade(new DateOnly(2026, 12, 1), 1m, ExitReason.T1),
            Trade(new DateOnly(2026, 12, 2), -1m, ExitReason.Stop),
            Trade(new DateOnly(2026, 12, 3), 0.2m, ExitReason.Time),
            Trade(new DateOnly(2026, 12, 4), -1m, ExitReason.Stop),
        ];

        BacktestStatistics stats = BacktestStatistics.From(trades);

        Assert.Equal(4, stats.Trades);
        Assert.Equal(2, stats.Wins);
        Assert.Equal(2, stats.Losses);
        Assert.Equal((1, 2, 1, 0), (stats.T1Exits, stats.Stops, stats.TimeExits, stats.OtherExits));
        Assert.Equal(0.5m, stats.WinRate);
        Assert.Equal(-0.8m, stats.TotalR);
        Assert.Equal(-0.2m, stats.AverageR);
    }

    [Fact]
    public void Drawdown_is_the_deepest_fall_from_a_running_peak_in_trade_order()
    {
        // Cumulative R: 1, 0, -1, 1, 0 (peak 1 then trough -1 gives 2; later fall of 1 is smaller).
        BacktestStatistics stats = BacktestStatistics.From(
        [
            Trade(new DateOnly(2026, 12, 1), 1m),
            Trade(new DateOnly(2026, 12, 2), -1m),
            Trade(new DateOnly(2026, 12, 3), -1m),
            Trade(new DateOnly(2026, 12, 4), 2m),
            Trade(new DateOnly(2026, 12, 7), -1m),
        ]);

        Assert.Equal(2m, stats.MaxDrawdownR);
    }

    [Fact]
    public void Drawdown_counts_from_the_start_when_the_first_trades_lose()
    {
        Assert.Equal(2m, BacktestStatistics.From([Trade(new DateOnly(2026, 12, 1), -1m), Trade(new DateOnly(2026, 12, 2), -1m)]).MaxDrawdownR);
    }

    [Fact]
    public void The_longest_losing_streak_counts_trades_at_or_below_zero()
    {
        BacktestStatistics stats = BacktestStatistics.From(
        [
            Trade(new DateOnly(2026, 12, 1), -1m),
            Trade(new DateOnly(2026, 12, 2), 0m),
            Trade(new DateOnly(2026, 12, 3), -1m),
            Trade(new DateOnly(2026, 12, 4), 1m),
            Trade(new DateOnly(2026, 12, 7), -1m),
        ]);

        Assert.Equal(3, stats.LongestLosingStreak);
    }

    [Fact]
    public void Results_group_by_month_in_date_order_and_by_weekday_starting_Monday()
    {
        BacktestStatistics stats = BacktestStatistics.From(
        [
            Trade(new DateOnly(2026, 11, 27), 1m),     // Friday
            Trade(new DateOnly(2026, 12, 1), -1m),     // Tuesday
            Trade(new DateOnly(2026, 12, 4), 1m),      // Friday
            Trade(new DateOnly(2026, 12, 7), 1m),      // Monday
        ]);

        Assert.Equal(["2026-11", "2026-12"], stats.ByMonth.Select(m => m.Label));
        Assert.Equal((1, 1, 1m), (stats.ByMonth[0].Trades, stats.ByMonth[0].Wins, stats.ByMonth[0].TotalR));
        Assert.Equal((3, 2, 1m), (stats.ByMonth[1].Trades, stats.ByMonth[1].Wins, stats.ByMonth[1].TotalR));
        Assert.Equal(["Mon", "Tue", "Fri"], stats.ByWeekday.Select(d => d.Label));
        Assert.Equal(2, stats.ByWeekday[2].Trades);
    }

    [Theory]
    [InlineData(0.5, "50.0%")]
    [InlineData(0.55555, "55.6%")]
    [InlineData(1, "100.0%")]
    public void Percentages_are_formatted_with_one_decimal_regardless_of_culture(double ratio, string expected)
    {
        Assert.Equal(expected, BacktestStatistics.Percent((decimal)ratio));
    }
}
