using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using OrbBot.Application.Backtesting;
using OrbBot.Application.Tests.Fakes;
using OrbBot.Core.Domain;
using OrbBot.Core.Settings;

namespace OrbBot.Application.Tests;

/// <summary>The report lists everything spec section 6 asks for, and is a pure function of the result.</summary>
public sealed class BacktestReportBuilderTests
{
    private static async Task<BacktestResult> WorkedExample(OrbSettings? settings = null, IEnumerable<Candle>? candles = null)
    {
        var runner = new BacktestRunner(
            new InMemoryCandleSource(candles ?? Days.NiftyWorkedExample(Days.Tuesday, new Dictionary<string, (decimal, decimal)> { ["10:22"] = (25_965m, 25_900m) })),
            new FixedCalendar(),
            settings ?? new OrbSettings(),
            NullLogger<BacktestRunner>.Instance);
        return await runner.RunAsync(new BacktestRequest(Days.Tuesday, Days.Tuesday), CancellationToken.None);
    }

    [Fact]
    public async Task The_report_files_are_the_documented_set_and_the_console_text_is_the_report_file()
    {
        BacktestReportFiles report = BacktestReportBuilder.Build(await WorkedExample());

        Assert.Equal(["report.txt", "settings.json", "signals.csv", "trades.csv"], report.Files.Keys.ToArray());
        Assert.Equal(report.Files["report.txt"], report.ConsoleText);
    }

    [Fact]
    public async Task The_text_report_covers_settings_days_signals_trades_and_breakdowns()
    {
        string text = BacktestReportBuilder.Build(await WorkedExample()).ConsoleText;

        Assert.Contains("Data range: 2026-12-22 to 2026-12-22", text, StringComparison.Ordinal);
        Assert.Contains("Underlyings: NIFTY, SENSEX", text, StringComparison.Ordinal);
        Assert.Contains("Exits simulated on: 1-minute candles for 1 trade(s), 5-minute candles for 0 trade(s)", text, StringComparison.Ordinal);
        Assert.Contains("Skip limit: R above 0.4% of entry", text, StringComparison.Ordinal);
        Assert.Contains("Evaluated: 1", text, StringComparison.Ordinal);
        Assert.Contains("Excluded: 0 (weekends 0, holidays 0, data gaps 0)", text, StringComparison.Ordinal);
        Assert.Contains("Completed: 1 (taken 1, skipped 0, superseded 0)", text, StringComparison.Ordinal);
        Assert.Contains("T1 wins: 1; stops: 0; time exits: 0; other exits: 0", text, StringComparison.Ordinal);
        Assert.Contains("Win rate: 100.0% (1 wins, 0 losses", text, StringComparison.Ordinal);
        Assert.Contains("Average R: 1.00; total R: 1.00", text, StringComparison.Ordinal);
        Assert.Contains("Maximum drawdown: 0.00R; longest losing streak: 0", text, StringComparison.Ordinal);
        Assert.Contains("2026-12  trades   1  wins   1  total    1.00R", text, StringComparison.Ordinal);
        Assert.Contains("Tue      trades   1  wins   1  total    1.00R", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_trades_csv_has_one_row_per_trade_with_the_levels()
    {
        string csv = BacktestReportBuilder.Build(await WorkedExample()).Files["trades.csv"];
        string[] lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal("date,underlying,direction,entry_time,entry,r_points,stop,t1,exit_reason,exit_time,exit_level,result_r,lots,exit_candles,triggers", lines[0]);
        Assert.Equal(
            "2026-12-22,NIFTY,Upside,2026-12-22T09:40:00+05:30,25900,60,25840,25960,T1,2026-12-22T10:23:00+05:30,25960,1.0000,1,1m,FiveMinuteConfirmation",
            Assert.Single(lines.Skip(1)));
    }

    [Fact]
    public async Task The_signals_csv_lists_skipped_signals_with_their_reason()
    {
        var wide = new List<Candle>
        {
            Days.Range(Underlying.Nifty, Days.Tuesday, 25_920m, 25_700m),
            Days.Five(Underlying.Nifty, Days.Tuesday, "09:30", 25_925m),
            Days.Five(Underlying.Nifty, Days.Tuesday, "09:35", 25_930m),
        };

        string[] lines = BacktestReportBuilder.Build(await WorkedExample(candles: wide)).Files["signals.csv"].Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal("date,underlying,direction,completed_at,entry,r_points,stop,outcome,skip_reason,detail", lines[0]);
        Assert.Contains("Skipped,RiskExceedsLimit,R 120 above limit 103.72", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_settings_file_records_the_settings_used()
    {
        string json = BacktestReportBuilder.Build(await WorkedExample(new OrbSettings { SkipRiskPercent = 0.5m })).Files["settings.json"];

        Assert.Contains("\"SkipRiskPercent\": 0.5", json, StringComparison.Ordinal);
        Assert.Contains("\"ExitMode\": \"BookAtT1\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_run_id_names_the_range_and_underlyings_and_changes_with_the_settings()
    {
        string same1 = BacktestReportBuilder.Build(await WorkedExample()).RunId;
        string same2 = BacktestReportBuilder.Build(await WorkedExample()).RunId;
        string other = BacktestReportBuilder.Build(await WorkedExample(new OrbSettings { SkipRiskPercent = 0.5m })).RunId;

        Assert.Matches(new Regex("^20261222_20261222_NIFTY-SENSEX_[0-9a-f]{8}$"), same1);
        Assert.Equal(same1, same2);
        Assert.NotEqual(same1, other);
    }

    [Fact]
    public async Task Five_minute_exits_come_with_the_cautious_side_warning()
    {
        List<Candle> candles = Days.NiftyWorkedExample(Days.Tuesday, withOneMinute: false, withFiveMinuteExits: true);

        string text = BacktestReportBuilder.Build(await WorkedExample(candles: candles)).ConsoleText;

        Assert.Contains("5-minute candles for 1 trade(s)", text, StringComparison.Ordinal);
        Assert.Contains("count as a stop", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_trades_gives_a_report_that_says_so_rather_than_failing()
    {
        var runner = new BacktestRunner(new InMemoryCandleSource([]), new FixedCalendar(), new OrbSettings(), NullLogger<BacktestRunner>.Instance);
        BacktestResult empty = await runner.RunAsync(new BacktestRequest(Days.Tuesday, Days.Tuesday), CancellationToken.None);

        string text = BacktestReportBuilder.Build(empty).ConsoleText;

        Assert.Contains("Data-gap days: 2026-12-22", text, StringComparison.Ordinal);
        Assert.Contains("Win rate: 0.0%", text, StringComparison.Ordinal);
        Assert.Contains("no trades", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_rupee_estimate_is_labelled_as_a_rough_estimate_and_uses_the_inputs()
    {
        BacktestResult result = await WorkedExample();

        string text = BacktestReportBuilder.Build(result, new RupeeModel(LotSize: 75, CostPerTrade: 100m)).ConsoleText;

        // 1R = 60 points x delta 0.65 x 75 = 2,925 gross, minus 100 costs = 2,825.
        Assert.Contains("ROUGH ESTIMATE", text, StringComparison.Ordinal);
        Assert.Contains("Estimated total: Rs 2825", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Rupee estimate", BacktestReportBuilder.Build(result).ConsoleText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_result_that_rounds_to_zero_never_prints_as_negative_zero()
    {
        // A time exit one point under entry is -1/60 R = -0.0167, which shows as 0.02 in 2 places; make it smaller still.
        BacktestResult result = await WorkedExample();
        BacktestTrade tiny = result.Trades[0] with { ResultInR = -0.001m };

        string text = BacktestReportBuilder.Build(result with { Trades = [tiny] }).ConsoleText;

        Assert.Contains("Total R: 0.00", text.Replace("total R: 0.00", "Total R: 0.00", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("-0.00", text, StringComparison.Ordinal);
    }
}
