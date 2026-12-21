using OrbBot.Core.Domain;
using OrbBot.Core.Engines;
using OrbBot.Core.Settings;

namespace OrbBot.Core.Tests;

/// <summary>Spec section 10, tests 1-11, plus the data-quality behaviour that keeps the engine from guessing.</summary>
public sealed class OrbSignalEngineTests
{
    [Fact]
    public void Test01_two_five_minute_closes_above_H_complete_an_upside_signal_at_the_second_close()
    {
        var run = new SignalRunner().WithRange().Feed(
            Fx.Five("09:30", 25_890m),
            Fx.Five("09:35", 25_900m));

        Signal signal = Assert.IsType<Signal>(run.Accepted);
        Assert.Equal(Direction.Upside, signal.Direction);
        Assert.Equal(Fx.At("09:40"), signal.CompletedAt);
        Assert.Equal(25_900m, signal.EntryLevel);
        Assert.Equal(60m, signal.R);
        Assert.Equal(25_840m, signal.Levels.Stop);
        Assert.Equal(25_960m, signal.Levels.T1);
        Assert.Equal(26_020m, signal.Levels.T2);
        Assert.Equal(26_080m, signal.Levels.T3);
        Assert.Equal([TriggerReason.FiveMinuteConfirmation], signal.Reasons);
    }

    [Fact]
    public void Test01_candles_before_the_range_end_are_not_considered()
    {
        // 5-minute candles at 09:15, 09:20 and 09:25 sit inside the range window; only 09:30 onward counts.
        var run = new SignalRunner().WithRange().Feed(
            Fx.Five("09:15", 25_900m),
            Fx.Five("09:20", 25_900m),
            Fx.Five("09:25", 25_900m));

        Assert.Null(run.Accepted);
        Assert.Equal(0, run.State.Up.Count);
    }

    [Fact]
    public void Test02_downside_mirror_gives_a_put_signal_with_levels_below_entry()
    {
        var run = new SignalRunner().WithRange().Feed(
            Fx.Five("09:30", 25_790m),
            Fx.Five("09:35", 25_780m));

        Signal signal = Assert.IsType<Signal>(run.Accepted);
        Assert.Equal(Direction.Downside, signal.Direction);
        Assert.Equal(OptionRight.Put, signal.Direction.OptionRight());
        Assert.Equal(25_780m, signal.EntryLevel);
        Assert.Equal(60m, signal.R);
        Assert.Equal(25_840m, signal.Levels.Stop);
        Assert.Equal(25_720m, signal.Levels.T1);
        Assert.Equal(25_660m, signal.Levels.T2);
        Assert.Equal(25_600m, signal.Levels.T3);
    }

    [Fact]
    public void Test03_a_wick_above_H_with_a_close_inside_gives_no_signal_and_keeps_the_count_at_zero()
    {
        var run = new SignalRunner().WithRange().Feed(
            Fx.Five("09:30", 25_870m, high: 25_950m),
            Fx.Five("09:35", 25_870m, high: 25_950m));

        Assert.Null(run.Accepted);
        Assert.Equal(0, run.State.Up.Count);
        Assert.Empty(run.Events.OfType<SignalSkipped>());
    }

    [Fact]
    public void Test04_a_close_back_inside_resets_the_count_and_a_fresh_pair_is_needed()
    {
        var run = new SignalRunner().WithRange().Feed(
            Fx.Five("09:30", 25_890m),   // above, count 1
            Fx.Five("09:35", 25_870m),   // inside: cancels the attempt
            Fx.Five("09:40", 25_890m),   // above, count 1 again
            Fx.Five("09:45", 25_895m));  // second consecutive above: signal

        Signal signal = Assert.IsType<Signal>(run.Accepted);
        Assert.Equal(Fx.At("09:50"), signal.CompletedAt);
        Assert.Equal(25_895m, signal.EntryLevel);
    }

    [Fact]
    public void Test05_a_fifteen_minute_close_above_H_completes_the_signal_through_the_fifteen_minute_path()
    {
        var run = new SignalRunner().WithRange().Feed(
            Fx.Five("09:30", 25_870m),
            Fx.Five("09:35", 25_870m),
            Fx.Five("09:40", 25_890m),        // first above: count 1, closes 09:45
            Fx.Fifteen("09:30", 25_890m));    // closes 09:45 above H

        Signal signal = Assert.IsType<Signal>(run.Accepted);
        Assert.Equal(Fx.At("09:45"), signal.CompletedAt);
        Assert.Equal([TriggerReason.FifteenMinuteClose], signal.Reasons);
    }

    [Fact]
    public void Test06_both_paths_completing_at_the_same_close_make_one_signal_with_both_reasons()
    {
        var run = new SignalRunner().WithRange().Feed(
            Fx.Five("09:30", 25_870m),
            Fx.Five("09:35", 25_890m),
            Fx.Five("09:40", 25_900m),        // second close above: closes 09:45
            Fx.Fifteen("09:30", 25_900m));    // also closes 09:45 above H

        SignalAccepted accepted = Assert.Single(run.Events.OfType<SignalAccepted>());
        Assert.Equal(Fx.At("09:45"), accepted.Signal.CompletedAt);
        Assert.Equal(
            [TriggerReason.FiveMinuteConfirmation, TriggerReason.FifteenMinuteClose],
            accepted.Signal.Reasons);
        Assert.Equal(25_900m, accepted.Signal.EntryLevel);
    }

    [Fact]
    public void Test07_a_close_exactly_at_H_or_L_is_inside()
    {
        Assert.Equal(RangePosition.Inside, Fx.Worked.Classify(25_880m));
        Assert.Equal(RangePosition.Inside, Fx.Worked.Classify(25_800m));
        Assert.Equal(RangePosition.Above, Fx.Worked.Classify(25_880.05m));
        Assert.Equal(RangePosition.Below, Fx.Worked.Classify(25_799.95m));

        var run = new SignalRunner().WithRange().Feed(
            Fx.Five("09:30", 25_890m),
            Fx.Five("09:35", 25_880m),   // exactly H: inside, cancels the attempt
            Fx.Five("09:40", 25_890m));

        Assert.Null(run.Accepted);
        Assert.Equal(1, run.State.Up.Count);
    }

    [Fact]
    public void Test08_a_signal_completing_at_the_cutoff_is_valid()
    {
        var run = new SignalRunner().WithRange()
            .Feed(Fx.InsideFives("09:30", "13:45"))
            .Feed(Fx.Five("13:50", 25_890m), Fx.Five("13:55", 25_900m));   // second close lands at 14:00

        Signal signal = Assert.IsType<Signal>(run.Accepted);
        Assert.Equal(Fx.At("14:00"), signal.CompletedAt);
    }

    [Fact]
    public void Test08_a_signal_completing_after_the_cutoff_is_ignored()
    {
        var run = new SignalRunner().WithRange()
            .Feed(Fx.InsideFives("09:30", "13:55"))
            .Feed(Fx.Five("14:00", 25_890m), Fx.Five("14:05", 25_900m));   // second close lands at 14:10

        Assert.Null(run.Accepted);
        Assert.Empty(run.Events.OfType<CandleRejected>());
    }

    [Fact]
    public void Test08_a_fifteen_minute_close_after_the_cutoff_is_ignored()
    {
        var run = new SignalRunner().WithRange()
            .Feed(Fx.InsideFives("09:30", "13:55"))
            .Feed(Fx.Fifteen("14:00", 25_890m));   // closes 14:15

        Assert.Null(run.Accepted);
    }

    [Fact]
    public void Test09_a_signal_with_too_much_risk_is_skipped_and_the_direction_rearms_only_after_a_close_inside()
    {
        // Wide range: L 25,700, H 25,920, M 25,810. Any entry above H has R above 0.4% of entry.
        var run = new SignalRunner().WithRange(high: 25_920m, low: 25_700m).Feed(
            Fx.Five("09:30", 25_925m),
            Fx.Five("09:35", 25_930m));

        SignalSkipped skipped = Assert.Single(run.Events.OfType<SignalSkipped>());
        Assert.Equal(SkipReason.RiskExceedsLimit, skipped.Decision.Reason);
        Assert.Empty(run.Events.OfType<SignalAccepted>());
        Assert.False(run.State.Up.Armed);
        Assert.Equal(0, run.State.Up.Count);

        // Still above the range: the direction stays disarmed, so no second signal forms.
        run.Feed(Fx.Five("09:40", 25_935m), Fx.Five("09:45", 25_940m), Fx.Five("09:50", 25_945m));
        Assert.Single(run.Events.OfType<SignalSkipped>());
        Assert.False(run.State.Up.Armed);

        // A 5-minute close back inside re-arms; a fresh pair can then complete a new signal.
        run.Feed(Fx.Five("09:55", 25_900m));
        Assert.True(run.State.Up.Armed);
        run.Feed(Fx.Five("10:00", 25_925m), Fx.Five("10:05", 25_930m));
        Assert.Equal(2, run.Events.OfType<SignalSkipped>().Count());
    }

    [Fact]
    public void Test09_a_skip_on_the_five_minute_path_blocks_the_fifteen_minute_path_too()
    {
        var run = new SignalRunner().WithRange(high: 25_920m, low: 25_700m).Feed(
            Fx.Five("09:30", 25_925m),
            Fx.Five("09:35", 25_930m),          // skipped at 09:40
            Fx.Five("09:40", 25_930m),
            Fx.Five("09:45", 25_930m),
            Fx.Fifteen("09:30", 25_930m));      // closes 09:45 above H, but the direction is disarmed

        Assert.Single(run.Events.OfType<SignalSkipped>());
    }

    [Fact]
    public void Test09_both_paths_at_one_close_are_skipped_once()
    {
        var run = new SignalRunner().WithRange(high: 25_920m, low: 25_700m).Feed(
            Fx.Five("09:30", 25_900m),
            Fx.Five("09:35", 25_925m),
            Fx.Five("09:40", 25_930m),          // second close above: both paths complete at 09:45
            Fx.Fifteen("09:30", 25_930m));

        SignalSkipped skipped = Assert.Single(run.Events.OfType<SignalSkipped>());
        Assert.Equal(2, skipped.Signal.Reasons.Count);
    }

    [Fact]
    public void Test10_wide_range_upside_signal_is_skipped_with_R_120_against_a_103_72_limit()
    {
        var run = new SignalRunner().WithRange(high: 25_920m, low: 25_700m).Feed(
            Fx.Five("09:30", 25_925m),
            Fx.Five("09:35", 25_930m));

        SignalSkipped skipped = Assert.Single(run.Events.OfType<SignalSkipped>());
        Assert.Equal(25_930m, skipped.Signal.EntryLevel);
        Assert.Equal(120m, skipped.Decision.Risk);
        Assert.Equal(103.72m, skipped.Decision.Limit);
    }

    [Fact]
    public void Test10_wide_range_downside_signal_is_skipped_with_R_120_against_a_102_76_limit()
    {
        var run = new SignalRunner().WithRange(high: 25_920m, low: 25_700m).Feed(
            Fx.Five("09:30", 25_695m),
            Fx.Five("09:35", 25_690m));

        SignalSkipped skipped = Assert.Single(run.Events.OfType<SignalSkipped>());
        Assert.Equal(Direction.Downside, skipped.Signal.Direction);
        Assert.Equal(120m, skipped.Decision.Risk);
        Assert.Equal(102.76m, skipped.Decision.Limit);
    }

    [Fact]
    public void Test11_a_close_above_H_then_a_close_below_L_resets_up_and_starts_the_downside_count()
    {
        var run = new SignalRunner().WithRange().Feed(
            Fx.Five("09:30", 25_890m),
            Fx.Five("09:35", 25_790m));

        Assert.Equal(0, run.State.Up.Count);
        Assert.Equal(1, run.State.Down.Count);
        Assert.Null(run.Accepted);
    }

    [Fact]
    public void A_missing_five_minute_candle_breaks_the_consecutive_run()
    {
        // 09:35 never arrives. Two above closes that are not adjacent must not make a signal.
        var run = new SignalRunner().WithRange().Feed(
            Fx.Five("09:30", 25_890m),
            Fx.Five("09:40", 25_900m));

        Assert.Null(run.Accepted);
        Assert.Equal(1, run.State.Up.Count);
    }

    [Fact]
    public void Candles_before_the_range_is_known_are_rejected_not_guessed()
    {
        var run = new SignalRunner().Feed(Fx.Five("09:30", 25_890m));

        CandleRejected rejected = Assert.Single(run.Events.OfType<CandleRejected>());
        Assert.Equal(RejectReason.RangeUnavailable, rejected.Reason);
    }

    [Fact]
    public void A_duplicate_five_minute_candle_is_rejected_and_does_not_double_count()
    {
        var run = new SignalRunner().WithRange().Feed(Fx.Five("09:30", 25_890m));
        run.Feed(Fx.Five("09:30", 25_890m));

        Assert.Equal(RejectReason.OutOfOrder, Assert.Single(run.Events.OfType<CandleRejected>()).Reason);
        Assert.Equal(1, run.State.Up.Count);
        Assert.Null(run.Accepted);
    }

    [Fact]
    public void An_inconsistent_candle_is_rejected()
    {
        Candle bad = new(Fx.Spot(), CandleInterval.FiveMinutes, Fx.At("09:30"), 25_890m, 25_880m, 25_870m, 25_890m);   // open and close above high
        var run = new SignalRunner().WithRange().Feed(bad);

        Assert.Equal(RejectReason.InvalidCandle, Assert.Single(run.Events.OfType<CandleRejected>()).Reason);
    }

    [Fact]
    public void A_candle_from_the_option_chart_is_rejected()
    {
        Candle optionCandle = new(
            InstrumentRef.Option(Underlying.Nifty, new DateOnly(2026, 12, 29), 25_850m, OptionRight.Call),
            CandleInterval.FiveMinutes, Fx.At("09:30"), 180m, 190m, 175m, 185m);
        var run = new SignalRunner().WithRange().Feed(optionCandle);

        Assert.Equal(RejectReason.WrongInstrument, Assert.Single(run.Events.OfType<CandleRejected>()).Reason);
    }

    [Fact]
    public void The_range_candle_fixes_the_range_once_and_reports_it()
    {
        var run = new SignalRunner().WithRange();

        RangeFixed fixedRange = Assert.Single(run.Events.OfType<RangeFixed>());
        Assert.Equal(25_840m, fixedRange.Range.Mid);
        Assert.Equal(Fx.At("09:30"), fixedRange.At);

        run.Feed(Fx.RangeCandle(26_000m, 25_000m));
        Assert.Equal(25_880m, run.State.Range!.High);   // a second range candle cannot move a fixed range
    }

    [Fact]
    public void With_the_fifteen_minute_path_off_only_the_five_minute_pair_signals()
    {
        var run = new SignalRunner(new OrbSettings { AllowFifteenMinClose = false }).WithRange().Feed(
            Fx.Five("09:30", 25_870m),
            Fx.Five("09:35", 25_870m),
            Fx.Five("09:40", 25_890m),
            Fx.Fifteen("09:30", 25_890m));

        Assert.Null(run.Accepted);
    }

    [Fact]
    public void The_confirmation_count_is_configurable()
    {
        var run = new SignalRunner(new OrbSettings { ConfirmFiveMinCloses = 3 }).WithRange().Feed(
            Fx.Five("09:30", 25_890m),
            Fx.Five("09:35", 25_890m));
        Assert.Null(run.Accepted);

        run.Feed(Fx.Five("09:40", 25_890m));
        Assert.Equal(Fx.At("09:45"), Assert.IsType<Signal>(run.Accepted).CompletedAt);
    }

    [Fact]
    public void The_same_candles_always_give_the_same_decisions()
    {
        Candle[] day = [Fx.RangeCandle(25_880m, 25_800m), Fx.Five("09:30", 25_890m), Fx.Five("09:35", 25_900m)];

        var first = new SignalRunner().Feed(day);
        var second = new SignalRunner().Feed(day);

        Assert.Equal(first.Accepted, second.Accepted);
        Assert.Equal(first.State, second.State);
    }

    [Fact]
    public void Mixed_underlyings_or_close_times_in_one_call_are_a_caller_error()
    {
        var engine = new OrbSignalEngine(new OrbSettings(), new RiskFilter());
        UnderlyingState state = UnderlyingState.Initial(Underlying.Nifty);

        Assert.Throws<ArgumentException>(() => engine.OnCandlesClosed(state, [Fx.Five("09:30", 25_890m), Fx.Five("09:35", 25_890m)]));
        Assert.Throws<ArgumentException>(() => engine.OnCandlesClosed(state, [Fx.Five("09:30", 85_000m, u: Underlying.Sensex)]));
    }
}
