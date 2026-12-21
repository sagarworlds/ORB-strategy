using OrbBot.Core.Domain;
using OrbBot.Core.Engines;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;

namespace OrbBot.Core.Tests;

/// <summary>Spec section 10, tests 18-22: the one-trade-a-day rules.</summary>
public sealed class DayEngineTests
{
    private static readonly Underlying Nifty = Underlying.Nifty;
    private static readonly Underlying Sensex = Underlying.Sensex;

    private readonly DayEngine _engine = new(new OrbSettings(), new OrbSignalEngine(new OrbSettings(), new RiskFilter()));

    private sealed class FakeCalendar(Func<Exchange, DateOnly, bool> isOpen) : ITradingCalendar
    {
        public bool IsTradingDay(Exchange exchange, DateOnly tradeDate) => isOpen(exchange, tradeDate);

        public static FakeCalendar AlwaysOpen { get; } = new((_, _) => true);
    }

    private DayState Start() => _engine.StartDay(Fx.Day, FakeCalendar.AlwaysOpen);

    /// <summary>NIFTY range 25,800-25,880 (M 25,840).</summary>
    private static Candle NiftyRange() => Fx.RangeCandle(25_880m, 25_800m, Nifty);

    /// <summary>SENSEX range 84,000-84,300 (M 84,150): R at a 84,350 entry is 200, within the 0.4% limit of about 337.</summary>
    private static Candle SensexRange() => Fx.RangeCandle(84_300m, 84_000m, Sensex);

    private static Candle[] NiftyBreak(string firstStart) =>
        [Fx.Five(firstStart, 25_890m, u: Nifty), Fx.Five(Next(firstStart), 25_900m, u: Nifty)];

    private static Candle[] SensexBreak(string firstStart) =>
        [Fx.Five(firstStart, 84_320m, u: Sensex), Fx.Five(Next(firstStart), 84_350m, u: Sensex)];

    private static string Next(string hhmm) => TimeOnly.Parse(hhmm, System.Globalization.CultureInfo.InvariantCulture).AddMinutes(5).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void Test18_NIFTY_at_0940_and_SENSEX_at_0950_trade_only_NIFTY()
    {
        DayStep step = _engine.OnCandlesClosed(Start(), [NiftyRange(), SensexRange(), .. NiftyBreak("09:30"), .. SensexBreak("09:40")]);

        SignalAccepted accepted = Assert.Single(step.Events.OfType<SignalAccepted>());
        Assert.Equal(Nifty, accepted.Signal.Underlying);
        Assert.Equal(Fx.At("09:40"), accepted.Signal.CompletedAt);
        Assert.Equal(DayStatus.TradeOpen, step.State.Status);
        Assert.Equal(Nifty, step.State.TradedUnderlying);
        Assert.Equal(1, step.State.Budget.Used);
        Assert.Empty(step.Events.OfType<SignalSuperseded>());   // SENSEX's later candles were never evaluated
    }

    [Fact]
    public void Test18_the_first_index_to_signal_wins_even_if_it_is_not_the_tie_break()
    {
        DayStep step = _engine.OnCandlesClosed(Start(), [NiftyRange(), SensexRange(), .. SensexBreak("09:30"), .. NiftyBreak("09:40")]);

        Assert.Equal(Sensex, Assert.Single(step.Events.OfType<SignalAccepted>()).Signal.Underlying);
    }

    [Fact]
    public void Test19_both_signalling_on_the_same_close_takes_NIFTY_whatever_order_candles_arrive_in()
    {
        Candle[] candles = [SensexRange(), .. SensexBreak("09:30"), NiftyRange(), .. NiftyBreak("09:30")];

        DayStep step = _engine.OnCandlesClosed(Start(), candles);

        Assert.Equal(Nifty, Assert.Single(step.Events.OfType<SignalAccepted>()).Signal.Underlying);
        SignalSuperseded superseded = Assert.Single(step.Events.OfType<SignalSuperseded>());
        Assert.Equal(Sensex, superseded.Signal.Underlying);
        Assert.Equal(Nifty, superseded.Winner);
        Assert.Equal(1, step.State.Budget.Used);
    }

    [Fact]
    public void Test19_the_tie_break_is_configurable()
    {
        var settings = new OrbSettings { TieBreak = "SENSEX" };
        var engine = new DayEngine(settings, new OrbSignalEngine(settings, new RiskFilter()));
        DayState day = engine.StartDay(Fx.Day, FakeCalendar.AlwaysOpen);

        DayStep step = engine.OnCandlesClosed(day, [NiftyRange(), SensexRange(), .. NiftyBreak("09:30"), .. SensexBreak("09:30")]);

        Assert.Equal(Sensex, Assert.Single(step.Events.OfType<SignalAccepted>()).Signal.Underlying);
    }

    [Fact]
    public void Test20_after_a_stop_out_later_signals_are_ignored()
    {
        DayStep first = _engine.OnCandlesClosed(Start(), [NiftyRange(), SensexRange(), .. NiftyBreak("09:30")]);
        DayState closed = _engine.OnTradeClosed(first.State);
        Assert.Equal(DayStatus.Completed, closed.Status);

        // A fresh, valid NIFTY breakout in the opposite direction later in the day: no reverse trade, no second attempt.
        DayStep later = _engine.OnCandlesClosed(closed, [Fx.Five("10:00", 25_790m, u: Nifty), Fx.Five("10:05", 25_780m, u: Nifty), .. SensexBreak("10:10")]);

        Assert.Empty(later.Events);
        Assert.Equal(DayStatus.Completed, later.State.Status);
    }

    [Fact]
    public void Test20_candles_after_a_trade_is_taken_are_ignored_while_it_is_open()
    {
        DayState open = _engine.OnCandlesClosed(Start(), [NiftyRange(), SensexRange(), .. NiftyBreak("09:30")]).State;

        DayStep later = _engine.OnCandlesClosed(open, SensexBreak("09:40"));

        Assert.Empty(later.Events);
    }

    [Fact]
    public void Test21_no_signal_by_the_cutoff_reports_no_trade_exactly_once()
    {
        DayState day = Start();
        day = _engine.OnCandlesClosed(day, [NiftyRange(), SensexRange(), .. Fx.InsideFives("09:30", "13:55", u: Nifty)]).State;

        DayStep first = _engine.CloseEntryWindow(day);
        DayStep second = _engine.CloseEntryWindow(first.State);

        Assert.Equal(new NoTradeToday(Fx.Day), Assert.Single(first.Events));
        Assert.Equal(DayStatus.NoTrade, first.State.Status);
        Assert.Empty(second.Events);
    }

    [Fact]
    public void Test21_a_skipped_signal_still_means_no_trade_today()
    {
        // Wide NIFTY range: its breakout is skipped, nothing else signals.
        DayStep step = _engine.OnCandlesClosed(Start(), [
            Fx.RangeCandle(25_920m, 25_700m, Nifty),
            Fx.Five("09:30", 25_925m, u: Nifty),
            Fx.Five("09:35", 25_930m, u: Nifty)]);
        Assert.Single(step.Events.OfType<SignalSkipped>());
        Assert.Equal(DayStatus.Watching, step.State.Status);
        Assert.Equal(0, step.State.Budget.Used);

        Assert.Single(_engine.CloseEntryWindow(step.State).Events.OfType<NoTradeToday>());
    }

    [Fact]
    public void Test21_a_day_that_traded_does_not_report_no_trade()
    {
        DayState traded = _engine.OnCandlesClosed(Start(), [NiftyRange(), SensexRange(), .. NiftyBreak("09:30")]).State;

        Assert.Empty(_engine.CloseEntryWindow(traded).Events);
    }

    [Fact]
    public void Test22_a_weekend_is_not_a_trading_day_and_stays_silent()
    {
        var saturday = new DateOnly(2026, 12, 26);
        var calendar = new FakeCalendar((_, date) => date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday));

        DayState day = _engine.StartDay(saturday, calendar);

        Assert.Equal(DayStatus.NotTradingDay, day.Status);
        Assert.Empty(_engine.CloseEntryWindow(day).Events);   // no "no trade today" message on a non-trading day
        Assert.Empty(_engine.OnCandlesClosed(day, [Fx.RangeCandle(25_880m, 25_800m)]).Events);
    }

    [Fact]
    public void Test22_a_holiday_on_every_watched_exchange_is_not_a_trading_day()
    {
        DayState day = _engine.StartDay(Fx.Day, new FakeCalendar((_, _) => false));

        Assert.Equal(DayStatus.NotTradingDay, day.Status);
        Assert.Empty(_engine.CloseEntryWindow(day).Events);
    }

    [Fact]
    public void Test22_a_holiday_on_one_exchange_leaves_the_other_watched()
    {
        var bseHoliday = new FakeCalendar((exchange, _) => exchange != Exchange.Bse);

        DayState day = _engine.StartDay(Fx.Day, bseHoliday);

        Assert.Equal(DayStatus.Watching, day.Status);
        Assert.Equal([Nifty], day.Order);
        DayStep step = _engine.OnCandlesClosed(day, [SensexRange()]);
        Assert.Equal(RejectReason.UnknownUnderlying, Assert.Single(step.Events.OfType<CandleRejected>()).Reason);
    }

    [Fact]
    public void A_disabled_underlying_is_not_watched()
    {
        var settings = new OrbSettings { Underlyings = [new UnderlyingSetting(Nifty), new UnderlyingSetting(Sensex, Enabled: false)] };
        var engine = new DayEngine(settings, new OrbSignalEngine(settings, new RiskFilter()));

        Assert.Equal([Nifty], engine.StartDay(Fx.Day, FakeCalendar.AlwaysOpen).Order);
    }

    [Fact]
    public void Candles_from_another_day_are_rejected()
    {
        Candle yesterday = new(Fx.Spot(), CandleInterval.FifteenMinutes, Fx.At("09:15").AddDays(-1), 25_800m, 25_880m, 25_800m, 25_880m);

        DayStep step = _engine.OnCandlesClosed(Start(), [yesterday]);

        Assert.Equal(RejectReason.WrongDay, Assert.Single(step.Events.OfType<CandleRejected>()).Reason);
    }

    [Fact]
    public void Feeding_candles_one_by_one_gives_the_same_trade_as_feeding_them_together()
    {
        Candle[] day = [NiftyRange(), SensexRange(), .. NiftyBreak("09:30")];

        DayStep together = _engine.OnCandlesClosed(Start(), day);

        DayState state = Start();
        var events = new List<DayEvent>();
        foreach (Candle candle in day)
        {
            DayStep step = _engine.OnCandlesClosed(state, [candle]);
            state = step.State;
            events.AddRange(step.Events);
        }

        Assert.Equal(together.Events.OfType<SignalAccepted>().Single().Signal, events.OfType<SignalAccepted>().Single().Signal);
        Assert.Equal(together.State.Status, state.Status);
    }

    [Fact]
    public void Closing_a_trade_that_is_not_open_is_a_logic_error()
    {
        Assert.Throws<InvalidOperationException>(() => _engine.OnTradeClosed(Start()));
    }

    [Fact]
    public void A_signal_the_bot_was_not_ready_for_ends_the_day_with_no_trade()
    {
        DayState taken = _engine.OnCandlesClosed(Start(), [NiftyRange(), SensexRange(), .. NiftyBreak("09:30")]).State;

        DayState missed = _engine.MarkMissed(taken);

        Assert.Equal(DayStatus.Missed, missed.Status);
        Assert.Empty(_engine.OnCandlesClosed(missed, SensexBreak("09:40")).Events);   // nothing more happens today
        Assert.Empty(_engine.CloseEntryWindow(missed).Events);                          // and no "no trade today" message either
    }

    [Fact]
    public void Missing_a_signal_that_was_never_accepted_is_a_logic_error()
    {
        Assert.Throws<InvalidOperationException>(() => _engine.MarkMissed(Start()));
    }
}
