using OrbBot.Core.Domain;
using OrbBot.Core.Engines;
using OrbBot.Core.Settings;

namespace OrbBot.Core.Tests;

/// <summary>Spec section 10, tests 12-17. Worked example: CE entry 25,900, SL 25,840, T1 25,960, T2 26,020, T3 26,080.</summary>
public sealed class ExitEngineTests
{
    private readonly ExitEngine _engine = new(new OrbSettings());

    private static TradeState OpenCe(int lots = 1, ExitMode mode = ExitMode.BookAtT1) => TradeState.Open(Fx.UpSignal(), lots, mode);

    private static TradeState OpenPe(int lots = 1, ExitMode mode = ExitMode.BookAtT1) => TradeState.Open(Fx.DownSignal(), lots, mode);

    private static PositionExited SingleExit(ExitStep step) => Assert.Single(step.Events.OfType<PositionExited>());

    [Fact]
    public void Test12_CE_touching_M_before_T1_is_a_stop_of_minus_one_R()
    {
        ExitStep step = _engine.OnPrice(OpenCe(), 25_840m, Fx.At("09:58"));

        PositionExited exit = SingleExit(step);
        Assert.Equal(ExitReason.Stop, exit.Fill.Reason);
        Assert.Equal(25_840m, exit.Fill.Level);
        Assert.Equal(Fx.At("09:58"), exit.Time);
        Assert.True(exit.TradeClosed);
        Assert.Equal(-1m, step.State.ResultInR);
        Assert.False(step.State.IsOpen);
    }

    [Fact]
    public void Test12_a_price_between_M_and_T1_does_nothing()
    {
        ExitStep step = _engine.OnPrice(OpenCe(), 25_841m, Fx.At("10:00"));

        Assert.Empty(step.Events);
        Assert.True(step.State.IsOpen);
    }

    [Fact]
    public void Test12_a_gap_through_the_stop_records_the_real_worse_level()
    {
        ExitStep step = _engine.OnPrice(OpenCe(), 25_810m, Fx.At("09:58"));

        Assert.Equal(25_810m, SingleExit(step).Fill.Level);
        Assert.Equal(-1.5m, step.State.ResultInR);   // (25,810 - 25,900) / 60
    }

    [Fact]
    public void Test13_CE_reaching_T1_exits_the_whole_position_at_plus_one_R()
    {
        ExitStep step = _engine.OnPrice(OpenCe(), 25_960m, Fx.At("10:22"));

        PositionExited exit = SingleExit(step);
        Assert.Equal(ExitReason.T1, exit.Fill.Reason);
        Assert.Equal(25_960m, exit.Fill.Level);
        Assert.Equal(1m, step.State.ResultInR);
    }

    [Fact]
    public void Test14_a_candle_spanning_both_the_stop_and_T1_is_assumed_to_hit_the_stop_first()
    {
        Candle both = Fx.One("10:00", open: 25_900m, high: 25_970m, low: 25_830m, close: 25_950m);

        ExitStep step = _engine.OnCandle(OpenCe(), both);

        PositionExited exit = SingleExit(step);
        Assert.Equal(ExitReason.Stop, exit.Fill.Reason);
        Assert.Equal(25_840m, exit.Fill.Level);
        Assert.Equal(-1m, step.State.ResultInR);
    }

    [Fact]
    public void Test14_PE_candle_spanning_both_is_also_a_stop()
    {
        Candle both = Fx.One("10:00", open: 25_780m, high: 25_850m, low: 25_710m, close: 25_760m);

        ExitStep step = _engine.OnCandle(OpenPe(), both);

        Assert.Equal(ExitReason.Stop, SingleExit(step).Fill.Reason);
        Assert.Equal(-1m, step.State.ResultInR);
    }

    [Fact]
    public void A_candle_reaching_only_T1_exits_at_the_T1_level_not_the_candle_high()
    {
        Candle up = Fx.One("10:00", open: 25_920m, high: 25_990m, low: 25_915m, close: 25_985m);

        ExitStep step = _engine.OnCandle(OpenCe(), up);

        Assert.Equal(25_960m, SingleExit(step).Fill.Level);
        Assert.Equal(1m, step.State.ResultInR);
    }

    [Fact]
    public void A_candle_that_opens_beyond_the_stop_fills_at_its_open()
    {
        Candle gapDown = Fx.One("10:00", open: 25_820m, high: 25_835m, low: 25_800m, close: 25_810m);

        ExitStep step = _engine.OnCandle(OpenCe(), gapDown);

        Assert.Equal(25_820m, SingleExit(step).Fill.Level);
    }

    [Fact]
    public void A_candle_that_closes_at_or_before_the_entry_is_ignored()
    {
        ExitStep step = _engine.OnCandle(OpenCe(), Fx.One("09:39", 25_900m, 25_990m, 25_800m, 25_900m));

        Assert.Empty(step.Events);
        Assert.True(step.State.IsOpen);
    }

    [Fact]
    public void An_inconsistent_candle_cannot_be_simulated()
    {
        Candle bad = new(Fx.Spot(), CandleInterval.OneMinute, Fx.At("10:00"), 25_900m, 25_890m, 25_880m, 25_900m);

        Assert.Throws<ArgumentException>(() => _engine.OnCandle(OpenCe(), bad));
    }

    [Fact]
    public void Test15_time_exit_at_1515_with_the_index_at_25912_is_plus_point_two_R()
    {
        ExitStep step = _engine.OnPrice(OpenCe(), 25_912m, Fx.At("15:15"));

        PositionExited exit = SingleExit(step);
        Assert.Equal(ExitReason.Time, exit.Fill.Reason);
        Assert.Equal(25_912m, exit.Fill.Level);
        Assert.Equal(0.2m, step.State.ResultInR);
    }

    [Fact]
    public void Test15_nothing_exits_before_the_time_exit()
    {
        ExitStep step = _engine.OnPrice(OpenCe(), 25_912m, Fx.At("15:14"));

        Assert.Empty(step.Events);
    }

    [Fact]
    public void Test15_a_candle_closing_at_the_time_exit_exits_at_its_close()
    {
        ExitStep step = _engine.OnCandle(OpenCe(), Fx.One("15:14", 25_905m, 25_915m, 25_900m, 25_912m));

        PositionExited exit = SingleExit(step);
        Assert.Equal(ExitReason.Time, exit.Fill.Reason);
        Assert.Equal(25_912m, exit.Fill.Level);
        Assert.Equal(Fx.At("15:15"), exit.Time);
    }

    [Fact]
    public void A_stop_hit_wins_over_the_time_exit_on_the_same_update()
    {
        ExitStep step = _engine.OnPrice(OpenCe(), 25_830m, Fx.At("15:15"));

        Assert.Equal(ExitReason.Stop, SingleExit(step).Fill.Reason);
    }

    [Fact]
    public void Test16_runners_book_half_at_T1_and_move_the_stop_to_entry()
    {
        ExitStep step = _engine.OnPrice(OpenCe(lots: 2, ExitMode.Runners), 25_960m, Fx.At("10:00"));

        PositionExited exit = SingleExit(step);
        Assert.Equal(ExitReason.T1, exit.Fill.Reason);
        Assert.Equal(1, exit.Fill.Lots);
        Assert.False(exit.TradeClosed);
        StopMoved moved = Assert.Single(step.Events.OfType<StopMoved>());
        Assert.Equal(25_900m, moved.To);
        Assert.Equal(25_900m, step.State.StopLevel);
        Assert.Equal(1, step.State.RemainingLots);
        Assert.Null(step.State.ResultInR);
    }

    [Fact]
    public void Test16_runners_T2_moves_the_stop_to_T1_and_the_rest_exits_at_T3()
    {
        TradeState state = OpenCe(lots: 2, ExitMode.Runners);
        state = _engine.OnPrice(state, 25_960m, Fx.At("10:00")).State;

        ExitStep atT2 = _engine.OnPrice(state, 26_020m, Fx.At("10:30"));
        Assert.Equal(25_960m, Assert.Single(atT2.Events.OfType<StopMoved>()).To);
        Assert.Empty(atT2.Events.OfType<PositionExited>());

        ExitStep atT3 = _engine.OnPrice(atT2.State, 26_080m, Fx.At("11:00"));
        PositionExited last = SingleExit(atT3);
        Assert.Equal(ExitReason.T3, last.Fill.Reason);
        Assert.True(last.TradeClosed);
        Assert.Equal(2m, atT3.State.ResultInR);   // (1 lot x +1R + 1 lot x +3R) / 2 lots
    }

    [Fact]
    public void Test16_runners_remainder_stopped_at_entry_after_T1_gives_half_the_gain()
    {
        TradeState state = _engine.OnPrice(OpenCe(lots: 2, ExitMode.Runners), 25_960m, Fx.At("10:00")).State;

        ExitStep step = _engine.OnPrice(state, 25_900m, Fx.At("10:10"));

        PositionExited exit = SingleExit(step);
        Assert.Equal(ExitReason.Stop, exit.Fill.Reason);
        Assert.Equal(25_900m, exit.Fill.Level);
        Assert.Equal(0.5m, step.State.ResultInR);
    }

    [Fact]
    public void Test16_runners_remainder_stopped_at_T1_after_T2_locks_in_plus_one_R()
    {
        TradeState state = OpenCe(lots: 2, ExitMode.Runners);
        state = _engine.OnPrice(state, 25_960m, Fx.At("10:00")).State;
        state = _engine.OnPrice(state, 26_020m, Fx.At("10:30")).State;

        ExitStep step = _engine.OnPrice(state, 25_960m, Fx.At("10:40"));

        Assert.Equal(ExitReason.Stop, SingleExit(step).Fill.Reason);
        Assert.Equal(1m, step.State.ResultInR);
    }

    [Fact]
    public void Test16_runners_odd_lots_round_the_first_exit_down()
    {
        ExitStep step = _engine.OnPrice(OpenCe(lots: 3, ExitMode.Runners), 25_960m, Fx.At("10:00"));

        Assert.Equal(1, SingleExit(step).Fill.Lots);
        Assert.Equal(2, step.State.RemainingLots);
    }

    [Fact]
    public void Test16_runners_one_big_tick_walks_through_every_step_in_order()
    {
        ExitStep step = _engine.OnPrice(OpenCe(lots: 2, ExitMode.Runners), 26_100m, Fx.At("10:00"));

        Assert.Collection(
            step.Events,
            e => Assert.Equal(ExitReason.T1, Assert.IsType<PositionExited>(e).Fill.Reason),
            e => Assert.Equal(ExitReason.T1, Assert.IsType<StopMoved>(e).Trigger),
            e => Assert.Equal(ExitReason.T2, Assert.IsType<StopMoved>(e).Trigger),
            e => Assert.Equal(ExitReason.T3, Assert.IsType<PositionExited>(e).Fill.Reason));
        Assert.False(step.State.IsOpen);
    }

    [Fact]
    public void Test16_runners_a_candle_that_hits_T1_and_returns_to_entry_is_assumed_to_stop_the_rest()
    {
        TradeState state = OpenCe(lots: 2, ExitMode.Runners);
        Candle spike = Fx.One("10:00", open: 25_910m, high: 25_965m, low: 25_899m, close: 25_930m);

        ExitStep step = _engine.OnCandle(state, spike);

        Assert.Equal([ExitReason.T1, ExitReason.Stop], step.Events.OfType<PositionExited>().Select(e => e.Fill.Reason).ToArray());
        Assert.Equal(0.5m, step.State.ResultInR);
    }

    [Fact]
    public void Test17_PE_price_at_or_above_M_is_a_stop()
    {
        ExitStep step = _engine.OnPrice(OpenPe(), 25_840m, Fx.At("09:58"));

        Assert.Equal(ExitReason.Stop, SingleExit(step).Fill.Reason);
        Assert.Equal(-1m, step.State.ResultInR);
    }

    [Fact]
    public void Test17_PE_price_at_or_below_T1_exits_at_plus_one_R()
    {
        ExitStep step = _engine.OnPrice(OpenPe(), 25_720m, Fx.At("10:22"));

        PositionExited exit = SingleExit(step);
        Assert.Equal(ExitReason.T1, exit.Fill.Reason);
        Assert.Equal(25_720m, exit.Fill.Level);
        Assert.Equal(1m, step.State.ResultInR);
    }

    [Fact]
    public void Test17_PE_time_exit_below_entry_is_a_gain()
    {
        ExitStep step = _engine.OnPrice(OpenPe(), 25_768m, Fx.At("15:15"));

        Assert.Equal(0.2m, step.State.ResultInR);   // (25,780 - 25,768) / 60
    }

    [Fact]
    public void Test17_PE_runners_mirror_the_call_flow()
    {
        TradeState state = OpenPe(lots: 2, ExitMode.Runners);
        state = _engine.OnPrice(state, 25_720m, Fx.At("10:00")).State;
        Assert.Equal(25_780m, state.StopLevel);

        state = _engine.OnPrice(state, 25_660m, Fx.At("10:30")).State;
        Assert.Equal(25_720m, state.StopLevel);

        ExitStep done = _engine.OnPrice(state, 25_600m, Fx.At("11:00"));
        Assert.Equal(2m, done.State.ResultInR);
    }

    [Fact]
    public void Once_closed_a_trade_ignores_further_prices()
    {
        TradeState closed = _engine.OnPrice(OpenCe(), 25_960m, Fx.At("10:22")).State;

        ExitStep step = _engine.OnPrice(closed, 25_000m, Fx.At("10:23"));

        Assert.Empty(step.Events);
        Assert.Equal(1m, step.State.ResultInR);
    }

    [Theory]
    [InlineData(ExitReason.KillSwitch)]
    [InlineData(ExitReason.Manual)]
    public void An_immediate_exit_closes_everything_at_the_given_price(ExitReason reason)
    {
        ExitStep step = _engine.ExitNow(OpenCe(lots: 2, ExitMode.Runners), reason, 25_930m, Fx.At("11:00"));

        PositionExited exit = SingleExit(step);
        Assert.Equal(reason, exit.Fill.Reason);
        Assert.Equal(2, exit.Fill.Lots);
        Assert.Equal(0.5m, step.State.ResultInR);
    }

    [Fact]
    public void Runners_needs_two_lots_and_a_trade_needs_one()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TradeState.Open(Fx.UpSignal(), 1, ExitMode.Runners));
        Assert.Throws<ArgumentOutOfRangeException>(() => TradeState.Open(Fx.UpSignal(), 0, ExitMode.BookAtT1));
    }
}
