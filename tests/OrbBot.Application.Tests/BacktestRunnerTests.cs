using Microsoft.Extensions.Logging.Abstractions;
using OrbBot.Application.Backtesting;
using OrbBot.Application.Tests.Fakes;
using OrbBot.Core.Domain;
using OrbBot.Core.Engines;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;
using OrbBot.Core.Time;

namespace OrbBot.Application.Tests;

/// <summary>The backtester runs the same engines as live mode; these tests pin what it does with a day of candles.</summary>
public sealed class BacktestRunnerTests
{
    private static readonly DateOnly Tue = Days.Tuesday;
    private static readonly Underlying Nifty = Underlying.Nifty;
    private static readonly Underlying Sensex = Underlying.Sensex;

    private static BacktestRunner Runner(IEnumerable<Candle> candles, OrbSettings? settings = null, ITradingCalendar? calendar = null) =>
        new(new InMemoryCandleSource(candles), calendar ?? new FixedCalendar(), settings ?? new OrbSettings(), NullLogger<BacktestRunner>.Instance);

    private static Task<BacktestResult> Run(BacktestRunner runner, DateOnly? from = null, DateOnly? to = null, int lots = 1) =>
        runner.RunAsync(new BacktestRequest(from ?? Tue, to ?? Tue, lots), CancellationToken.None);

    private static Dictionary<string, (decimal High, decimal Low)> Spike(string minute, decimal high, decimal low) => new() { [minute] = (high, low) };

    [Fact]
    public async Task The_worked_example_reproduces_spec_test_1_through_the_whole_pipeline()
    {
        // Range L 25,800 / H 25,880; closes 25,890 and 25,900 on the 5-minute chart; a 1-minute candle reaches T1 at 10:22.
        BacktestResult result = await Run(Runner(Days.NiftyWorkedExample(Tue, Spike("10:22", 25_965m, 25_900m))));

        SignalRecord signal = Assert.Single(result.Signals);
        Assert.Equal((SignalOutcome.Taken, Direction.Upside, 25_900m, 60m, 25_840m), (signal.Outcome, signal.Direction, signal.Entry, signal.R, signal.Stop));
        Assert.Equal(Ist.At(Tue, new TimeOnly(9, 40)), signal.CompletedAt);

        BacktestTrade trade = Assert.Single(result.Trades);
        Assert.Equal(25_960m, trade.Signal.Levels.T1);
        Assert.Equal(26_020m, trade.Signal.Levels.T2);
        Assert.Equal(26_080m, trade.Signal.Levels.T3);
        Assert.Equal((ExitReason.T1, 25_960m, 1m, ExitGranularity.OneMinute), (trade.ExitReason, trade.ExitLevel, trade.ResultInR, trade.Granularity));
        Assert.Equal(Ist.At(Tue, new TimeOnly(10, 23)), trade.ExitTime);
        Assert.Equal(1, result.DaysEvaluated);
    }

    [Fact]
    public async Task A_minute_that_trades_at_M_is_a_stop()
    {
        BacktestResult result = await Run(Runner(Days.NiftyWorkedExample(Tue, Spike("09:58", 25_900m, 25_840m))));

        BacktestTrade trade = Assert.Single(result.Trades);
        Assert.Equal((ExitReason.Stop, 25_840m, -1m), (trade.ExitReason, trade.ExitLevel, trade.ResultInR));
    }

    [Fact]
    public async Task A_minute_that_spans_both_the_stop_and_T1_counts_as_a_stop()
    {
        BacktestResult result = await Run(Runner(Days.NiftyWorkedExample(Tue, Spike("10:00", 25_970m, 25_830m))));

        Assert.Equal(ExitReason.Stop, Assert.Single(result.Trades).ExitReason);
    }

    [Fact]
    public async Task A_quiet_day_exits_at_the_time_exit_at_the_closing_price()
    {
        BacktestResult result = await Run(Runner(Days.NiftyWorkedExample(Tue)));

        BacktestTrade trade = Assert.Single(result.Trades);
        Assert.Equal((ExitReason.Time, 0m), (trade.ExitReason, trade.ResultInR));
        Assert.Equal(Ist.At(Tue, new TimeOnly(15, 15)), trade.ExitTime);
    }

    [Fact]
    public async Task Without_one_minute_candles_exits_use_five_minute_candles_and_say_so()
    {
        BacktestResult result = await Run(Runner(Days.NiftyWorkedExample(Tue, Spike("10:20", 25_965m, 25_900m), withOneMinute: false, withFiveMinuteExits: true)));

        BacktestTrade trade = Assert.Single(result.Trades);
        Assert.Equal((ExitReason.T1, ExitGranularity.FiveMinute), (trade.ExitReason, trade.Granularity));
    }

    [Fact]
    public async Task Incomplete_one_minute_data_falls_back_to_five_minute_candles()
    {
        List<Candle> candles = Days.NiftyWorkedExample(Tue, withOneMinute: false, withFiveMinuteExits: true);
        candles.AddRange(Days.Flat(Nifty, CandleInterval.OneMinute, Tue, "09:40", "12:00", 25_900m));   // stops before the time exit

        BacktestResult result = await Run(Runner(candles));

        Assert.Equal(ExitGranularity.FiveMinute, Assert.Single(result.Trades).Granularity);
        Assert.Empty(result.UnresolvedTrades);
    }

    [Fact]
    public async Task A_trade_whose_exit_candles_run_out_is_unresolved_and_left_out_of_the_trades()
    {
        List<Candle> candles = Days.NiftyWorkedExample(Tue, withOneMinute: false);
        candles.AddRange(Days.Flat(Nifty, CandleInterval.OneMinute, Tue, "09:40", "12:00", 25_900m));

        BacktestResult result = await Run(Runner(candles));

        Assert.Empty(result.Trades);
        Assert.Equal(Tue, Assert.Single(result.UnresolvedTrades).Date);
        Assert.Single(result.Signals);
    }

    [Fact]
    public async Task A_resolved_trade_only_uses_candles_after_the_entry()
    {
        // A spike at 09:39 closes before the 09:40 entry and must not stop the trade out.
        List<Candle> candles = Days.NiftyWorkedExample(Tue);
        candles.AddRange(Days.Flat(Nifty, CandleInterval.OneMinute, Tue, "09:35", "09:39", 25_900m, Spike("09:39", 25_900m, 25_000m)));

        BacktestResult result = await Run(Runner(candles));

        Assert.Equal(ExitReason.Time, Assert.Single(result.Trades).ExitReason);
    }

    [Fact]
    public async Task A_skipped_signal_is_recorded_with_its_reason_and_is_not_traded()
    {
        var wide = new List<Candle>
        {
            Days.Range(Nifty, Tue, 25_920m, 25_700m),
            Days.Five(Nifty, Tue, "09:30", 25_925m),
            Days.Five(Nifty, Tue, "09:35", 25_930m),
        };

        BacktestResult result = await Run(Runner(wide));

        SignalRecord signal = Assert.Single(result.Signals);
        Assert.Equal((SignalOutcome.Skipped, SkipReason.RiskExceedsLimit), (signal.Outcome, signal.SkipReason));
        Assert.Empty(result.Trades);
        Assert.Equal(1, result.DaysEvaluated);
    }

    [Fact]
    public async Task When_both_indices_signal_on_the_same_close_NIFTY_trades_and_SENSEX_is_recorded_as_superseded()
    {
        List<Candle> candles = Days.NiftyWorkedExample(Tue);
        candles.AddRange(
        [
            Days.Range(Sensex, Tue, 84_300m, 84_000m),
            Days.Five(Sensex, Tue, "09:30", 84_320m),
            Days.Five(Sensex, Tue, "09:35", 84_350m),
        ]);

        BacktestResult result = await Run(Runner(candles));

        Assert.Equal([SignalOutcome.Taken, SignalOutcome.Superseded], result.Signals.Select(s => s.Outcome).ToArray());
        Assert.Equal(Nifty, Assert.Single(result.Trades).Signal.Underlying);
    }

    [Fact]
    public async Task An_underlying_with_no_range_candle_is_noted_but_the_day_still_runs()
    {
        BacktestResult result = await Run(Runner(Days.NiftyWorkedExample(Tue)));

        Assert.Equal(1, result.DaysEvaluated);
        Assert.Contains(result.DataNotes, n => n.Contains("SENSEX", StringComparison.Ordinal) && n.Contains("2026-12-22", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Days_are_classified_as_weekend_holiday_data_gap_or_evaluated()
    {
        // Sat 19 and Sun 20 are weekends; Mon 21, Wed 23 and Thu 24 are trading days with no data; Tue 22 has data; Fri 25 is a holiday.
        BacktestResult result = await Run(
            Runner(Days.NiftyWorkedExample(Tue), calendar: new FixedCalendar(new DateOnly(2026, 12, 25))),
            from: new DateOnly(2026, 12, 19),
            to: new DateOnly(2026, 12, 25));

        Assert.Equal(1, result.DaysEvaluated);
        Assert.Equal(
            [
                (new DateOnly(2026, 12, 19), ExcludedReason.Weekend),
                (new DateOnly(2026, 12, 20), ExcludedReason.Weekend),
                (new DateOnly(2026, 12, 21), ExcludedReason.NoData),
                (new DateOnly(2026, 12, 23), ExcludedReason.NoData),
                (new DateOnly(2026, 12, 24), ExcludedReason.NoData),
                (new DateOnly(2026, 12, 25), ExcludedReason.Holiday),
            ],
            result.ExcludedDays.Select(d => (d.Date, d.Reason)).ToArray());
    }

    [Fact]
    public async Task Rejected_candles_are_counted_by_reason()
    {
        List<Candle> candles = Days.NiftyWorkedExample(Tue);
        candles.Insert(1, Days.Five(Nifty, Tue, "09:25", 25_850m));   // before the range end: quietly not considered
        var source = new InMemoryCandleSource([.. candles, Days.Five(Nifty, Tue, "09:30", 25_890m)]);   // a duplicate 09:30 candle

        var runner = new BacktestRunner(source, new FixedCalendar(), new OrbSettings(), NullLogger<BacktestRunner>.Instance);
        BacktestResult result = await Run(runner);

        Assert.Equal(1, result.Rejections.Where(r => r.Key == RejectReason.OutOfOrder).Select(r => r.Value).SingleOrDefault());
    }

    [Fact]
    public async Task Two_runs_over_the_same_data_and_settings_give_identical_results_and_reports()
    {
        List<Candle> candles = Days.NiftyWorkedExample(Tue, Spike("10:22", 25_965m, 25_900m));

        BacktestResult first = await Run(Runner(candles));
        BacktestResult second = await Run(Runner(candles));

        Assert.Equal(first.Trades, second.Trades);
        Assert.Equal(first.Signals, second.Signals);
        BacktestReportFiles a = BacktestReportBuilder.Build(first);
        BacktestReportFiles b = BacktestReportBuilder.Build(second);
        Assert.Equal(a.RunId, b.RunId);
        Assert.Equal(a.Files.Keys, b.Files.Keys);
        Assert.All(a.Files, file => Assert.Equal(file.Value, b.Files[file.Key]));
    }

    [Fact]
    public async Task Runners_mode_simulates_the_partial_exit_and_trailing_stop()
    {
        var settings = new OrbSettings { ExitMode = ExitMode.Runners };
        // T1 at 10:00 (half out, stop to entry), then back to entry at 10:30: the rest stops at 0R.
        var spikes = new Dictionary<string, (decimal, decimal)> { ["10:00"] = (25_962m, 25_900m), ["10:30"] = (25_930m, 25_899m) };

        BacktestResult result = await Run(Runner(Days.NiftyWorkedExample(Tue, spikes), settings), lots: 2);

        BacktestTrade trade = Assert.Single(result.Trades);
        Assert.Equal((ExitReason.Stop, 0.5m, 2), (trade.ExitReason, trade.ResultInR, trade.Lots));
    }

    [Fact]
    public async Task Runners_mode_with_one_lot_is_refused()
    {
        BacktestRunner runner = Runner(Days.NiftyWorkedExample(Tue), new OrbSettings { ExitMode = ExitMode.Runners });

        await Assert.ThrowsAsync<ArgumentException>(() => Run(runner, lots: 1));
    }

    [Fact]
    public async Task An_end_date_before_the_start_date_is_refused()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Run(Runner([]), from: Tue, to: Tue.AddDays(-1)));
    }

    [Fact]
    public async Task A_failing_source_stops_the_run_with_its_error()
    {
        var source = new InMemoryCandleSource([]) { FailOnRequest = _ => new MarketDataException(MarketDataFailure.Unavailable, "disk gone") };
        var runner = new BacktestRunner(source, new FixedCalendar(), new OrbSettings(), NullLogger<BacktestRunner>.Instance);

        MarketDataException ex = await Assert.ThrowsAsync<MarketDataException>(() => Run(runner));

        Assert.Equal("disk gone", ex.Message);
    }

    [Fact]
    public async Task Only_enabled_underlyings_are_loaded()
    {
        var settings = new OrbSettings { Underlyings = [new UnderlyingSetting(Nifty), new UnderlyingSetting(Sensex, Enabled: false)] };
        var source = new InMemoryCandleSource(Days.NiftyWorkedExample(Tue));
        var runner = new BacktestRunner(source, new FixedCalendar(), settings, NullLogger<BacktestRunner>.Instance);

        BacktestResult result = await Run(runner);

        Assert.All(source.Requests, r => Assert.Equal(Nifty, r.Instrument.Underlying));
        Assert.Equal([Nifty], result.Underlyings);
    }
}
