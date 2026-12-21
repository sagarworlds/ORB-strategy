using OrbBot.Application.Live;
using OrbBot.Application.Tests.Fakes;
using OrbBot.Core.Domain;
using OrbBot.Core.Engines;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;
using OrbBot.Core.Time;

namespace OrbBot.Application.Tests.Live;

/// <summary>A whole trading day through the live orchestrator on a jumping clock: the messages, the journal and the timing.</summary>
public sealed class LiveSessionTests
{
    private static DateTimeOffset At(string hm) => Ist.At(LiveDay.Date, TimeOnly.Parse(hm, System.Globalization.CultureInfo.InvariantCulture));

    private static LiveOptions Fast(int lots = 1) => new() { DataProviderName = "Fyers", OrdersLabel = "off", PricePollInterval = TimeSpan.FromSeconds(15), Lots = lots };

    private static LiveHarness SignalDay(Func<DateTimeOffset, decimal>? price = null, LiveOptions? options = null, OrbSettings? settings = null) =>
        new(LiveDay.Nifty(LiveDay.SignalAt0940()), price ?? LiveDay.Steps(("10:22", 25_960m)), settings: settings, options: options);

    [Fact]
    public async Task The_worked_example_day_sends_exactly_the_messages_of_spec_section_7_1()
    {
        LiveHarness h = SignalDay(options: new LiveOptions { DataProviderName = "Fyers", OrdersLabel = "off" });

        await h.RunDayAsync();

        Assert.Equal(
            [NotificationKind.Startup, NotificationKind.Range, NotificationKind.Signal, NotificationKind.Exit, NotificationKind.Summary],
            h.Notifier.Sent.Select(m => m.Kind));
        Assert.Equal("ORB bot started · Tue 22 Dec · data: Fyers · orders: off\nWatching NIFTY", h.Notifier.Sent[0].Text);
        Assert.Equal("NIFTY range 09:15–09:30: H 25,880 · L 25,800 · M 25,840 (80 pts)\nSkip limit: R above 0.4% of entry (about 104 pts)", h.Notifier.Sent[1].Text);
        Assert.Equal(
            "NIFTY · BUY CE · upside break\n"
            + "Confirmed 09:40 (2 × 5-min closes above H)\n"
            + "Entry 25,900 · R 60\n"
            + "SL 25,840 · T1 25,960 · T2 26,020 · T3 26,080\n"
            + "Option: NIFTY 25850 CE · exp 29 Dec · LTP 182.50\n"
            + "Premium est. (Δ 0.65): SL ~143.50 · T1 ~221.50\n"
            + "Book at T1.",
            h.Notifier.Sent[2].Text);
        Assert.Equal("NIFTY T1 hit at 25,960 (10:22) · +1.0R · option LTP 182.50 · book now", h.Notifier.Sent[3].Text);
        Assert.Equal("Tue 22 Dec · 1 trade · NIFTY CE · +1.0R (T1)\nMonth so far: 1 trade · 1 W / 0 L · +1.0R", h.Notifier.Sent[4].Text);
    }

    [Fact]
    public async Task Messages_go_out_at_the_times_of_the_daily_timeline()
    {
        LiveHarness h = SignalDay();

        await h.RunDayAsync();

        Assert.Equal(At("08:55"), h.Notifier.Times[0]);                       // startup, as soon as the worker is up
        Assert.Equal(At("09:30").AddSeconds(3), h.Notifier.Times[1]);         // range: close + buffer
        Assert.Equal(At("09:40").AddSeconds(3), h.Notifier.Times[2]);         // signal: close + buffer
        Assert.Equal(At("15:20"), h.Notifier.Times[^1]);                      // summary
    }

    [Fact]
    public async Task A_day_with_no_signal_reports_no_trade_once_at_the_cutoff_and_then_the_summary()
    {
        var h = new LiveHarness(LiveDay.Nifty());

        await h.RunDayAsync();

        Assert.Equal(
            [NotificationKind.Startup, NotificationKind.Range, NotificationKind.NoTrade, NotificationKind.Summary],
            h.Notifier.Sent.Select(m => m.Kind));
        Assert.Equal("14:00 · no signal today", Assert.Single(h.Texts(NotificationKind.NoTrade)));
        Assert.Equal(At("14:00").AddSeconds(3), h.Notifier.Times[2]);
        Assert.Equal("Tue 22 Dec · no trade\nMonth so far: 0 trades · 0 W / 0 L · 0.0R", Assert.Single(h.Texts(NotificationKind.Summary)));
        Assert.Single(h.Journal.Of(JournalKind.NoTrade));
    }

    [Fact]
    public async Task A_holiday_runs_nothing_and_sends_nothing()
    {
        var h = new LiveHarness(LiveDay.Nifty());

        await h.Clock.RunAsync(h.NewSession(new FixedCalendar(LiveDay.Date)).RunDayAsync(LiveDay.Date, CancellationToken.None));

        Assert.Empty(h.Notifier.Sent);
        Assert.Equal(JournalKind.NotTradingDay, Assert.Single(h.Journal.All).Kind);
        Assert.Equal(At("08:55"), h.Clock.GetUtcNow());
    }

    [Fact]
    public async Task A_stop_hit_is_reported_and_ends_the_day()
    {
        LiveHarness h = SignalDay(LiveDay.Steps(("09:58", 25_840m)), Fast());

        await h.RunDayAsync();

        Assert.Equal("NIFTY stop hit at 25,840 (09:58) · −1.0R · done for today", Assert.Single(h.Texts(NotificationKind.Exit)));
        Assert.Equal("Tue 22 Dec · 1 trade · NIFTY CE · −1.0R (Stop)\nMonth so far: 1 trade · 0 W / 1 L · −1.0R", Assert.Single(h.Texts(NotificationKind.Summary)));
        Assert.Equal(-1m, h.ClosedTrade()!.ResultInR);
    }

    [Fact]
    public async Task The_time_exit_closes_an_open_trade_at_1515()
    {
        LiveHarness h = SignalDay(LiveDay.Steps(("15:14", 25_912m)), Fast());

        await h.RunDayAsync();

        Assert.Equal("NIFTY time exit 15:15 at 25,912 · +0.2R", Assert.Single(h.Texts(NotificationKind.Exit)));
        Assert.Equal(ExitReason.Time, h.ClosedTrade()!.FinalReason);
    }

    [Fact]
    public async Task A_skipped_signal_sends_no_alert_and_is_only_journaled()
    {
        List<Candle> day = LiveDay.Nifty(new Dictionary<string, decimal> { ["09:30"] = 25_925m, ["09:35"] = 25_930m });
        day[0] = Days.Range(Underlying.Nifty, LiveDay.Date, 25_920m, 25_700m);
        var h = new LiveHarness(day);

        await h.RunDayAsync();

        Assert.Empty(h.Texts(NotificationKind.Signal));
        Assert.Single(h.Journal.Of(JournalKind.SignalSkipped));
        Assert.Empty(h.Journal.Of(JournalKind.TradeOpened));
        Assert.Single(h.Texts(NotificationKind.NoTrade));
    }

    [Fact]
    public async Task Test27_a_late_candle_skips_that_check_and_alerts_once_without_crashing()
    {
        var h = new LiveHarness(LiveDay.Nifty());
        h.Candles.Withheld.Add(("NIFTY", CandleInterval.FiveMinutes, "10:00"));   // the candle that closes at 10:05 never arrives

        await h.RunDayAsync();

        Assert.Equal("NIFTY 10:05 candle late, check skipped", Assert.Single(h.Texts(NotificationKind.Warning)));
        Assert.Single(h.Journal.Of(JournalKind.CandleLate));
        DateTimeOffset warnedAt = h.Notifier.Times[h.Notifier.Sent.FindIndex(m => m.Kind == NotificationKind.Warning)];
        Assert.Equal(At("10:05").AddSeconds(3 + 30), warnedAt);   // asked at close + 3 s, retried for 30 s
        Assert.Single(h.Texts(NotificationKind.NoTrade));          // the day carried on to the cutoff
        Assert.Single(h.Texts(NotificationKind.Summary));
    }

    [Fact]
    public async Task Test27_a_candle_that_turns_up_within_the_retry_window_is_used()
    {
        var h = new LiveHarness(LiveDay.Nifty(LiveDay.SignalAt0940()), LiveDay.Steps(("10:22", 25_960m)));
        h.Candles.FailOnCall = null;
        int calls = 0;
        h.Candles.FailOnCall = _ => ++calls is >= 40 and <= 41 ? new MarketDataException(MarketDataFailure.Unavailable, "blip") : null;

        await h.RunDayAsync();

        Assert.Empty(h.Texts(NotificationKind.Warning));
        Assert.Single(h.Texts(NotificationKind.Signal));
    }

    [Fact]
    public async Task Three_failures_in_a_row_alert_once_and_the_bot_keeps_trying()
    {
        var h = new LiveHarness(LiveDay.Nifty());
        int calls = 0;
        h.Candles.FailOnCall = _ => ++calls is >= 30 and <= 33 ? new MarketDataException(MarketDataFailure.Unavailable, "provider down") : null;

        await h.RunDayAsync();

        string warning = Assert.Single(h.Texts(NotificationKind.Warning));
        Assert.StartsWith("Candle data: 3 failures in a row, still trying", warning, StringComparison.Ordinal);
        Assert.Single(h.Texts(NotificationKind.NoTrade));
    }

    [Fact]
    public async Task Test29_a_late_start_after_a_signal_already_completed_alerts_missed_takes_no_entry_and_ends_the_day()
    {
        var h = new LiveHarness(LiveDay.Nifty(LiveDay.SignalAt0940()), startAt: "10:30");

        await h.RunDayAsync();

        Assert.Equal("NIFTY upside signal completed at 09:40 before the bot was ready · missed, no entry today", Assert.Single(h.Texts(NotificationKind.Warning)));
        Assert.Empty(h.Texts(NotificationKind.Signal));
        Assert.Empty(h.Texts(NotificationKind.Exit));
        Assert.Empty(h.Texts(NotificationKind.NoTrade));
        Assert.Empty(h.Journal.Of(JournalKind.TradeOpened));
        Assert.Single(h.Journal.Of(JournalKind.SignalMissed));
        Assert.Equal(DayStatus.Missed, h.Snapshot.Current!.Status);
        Assert.Equal("Tue 22 Dec · no trade (a signal was missed: the bot was not ready)\nMonth so far: 0 trades · 0 W / 0 L · 0.0R", Assert.Single(h.Texts(NotificationKind.Summary)));
        Assert.Single(h.Texts(NotificationKind.Range));   // caught up on the range it had missed
    }

    [Fact]
    public async Task Test29_a_late_login_is_a_late_start_the_link_is_sent_once_and_the_signal_is_missed()
    {
        var h = new LiveHarness(LiveDay.Nifty(LiveDay.SignalAt0940()));
        h.Sessions[0].ReadyFrom = At("10:15");

        await h.RunDayAsync();

        Assert.Equal("Fyers login needed for today: https://example.invalid/login", Assert.Single(h.Texts(NotificationKind.LoginNeeded)));
        Assert.Contains("missed", Assert.Single(h.Texts(NotificationKind.Warning)), StringComparison.Ordinal);
        Assert.Empty(h.Texts(NotificationKind.Signal));
        Assert.Empty(h.Journal.Of(JournalKind.TradeOpened));
    }

    [Fact]
    public async Task A_login_that_never_comes_ends_the_day_at_the_cutoff_with_no_trade()
    {
        var h = new LiveHarness(LiveDay.Nifty(LiveDay.SignalAt0940()));
        h.Sessions[0].ReadyFrom = At("23:00");

        await h.RunDayAsync();

        Assert.Single(h.Texts(NotificationKind.LoginNeeded));
        Assert.Contains("Still not logged in at the entry cutoff", Assert.Single(h.Texts(NotificationKind.Warning)), StringComparison.Ordinal);
        Assert.Empty(h.Texts(NotificationKind.NoTrade));
        Assert.Empty(h.Journal.Of(JournalKind.TradeOpened));
    }

    [Fact]
    public async Task Test28_a_restart_mid_trade_rebuilds_from_the_journal_with_no_duplicate_alerts()
    {
        LiveHarness h = SignalDay();
        using var crash = new CancellationTokenSource();
        Task first = h.NewSession().RunDayAsync(LiveDay.Date, crash.Token);

        await h.Clock.RunUntilAsync(first, At("10:00"));      // the trade has been open for twenty minutes
        await crash.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        await h.RunDayAsync(h.NewSession());                   // the restarted bot

        Assert.Single(h.Texts(NotificationKind.Startup));
        Assert.Single(h.Texts(NotificationKind.Range));
        Assert.Single(h.Texts(NotificationKind.Signal));
        Assert.Single(h.Texts(NotificationKind.Exit));
        Assert.Single(h.Texts(NotificationKind.Summary));
        Assert.Single(h.Journal.Of(JournalKind.TradeOpened));
        Assert.Empty(h.Journal.Of(JournalKind.SignalMissed));
        Assert.Equal(1m, h.ClosedTrade()!.ResultInR);
        Assert.True(h.Quotes.IndexCalls > 0);
    }

    [Fact]
    public async Task Test28_a_restart_after_the_trade_closed_only_sends_the_summary()
    {
        LiveHarness h = SignalDay();
        using var crash = new CancellationTokenSource();
        Task first = h.NewSession().RunDayAsync(LiveDay.Date, crash.Token);
        await h.Clock.RunUntilAsync(first, At("11:00"));
        await crash.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        int sentBefore = h.Notifier.Sent.Count;

        await h.RunDayAsync(h.NewSession());

        Assert.Equal(sentBefore + 1, h.Notifier.Sent.Count);
        Assert.Equal(NotificationKind.Summary, h.Notifier.Sent[^1].Kind);
        Assert.Single(h.Texts(NotificationKind.Exit));
        Assert.Single(h.Journal.Of(JournalKind.TradeClosed));
    }

    [Fact]
    public async Task Test28_a_crash_before_the_signal_alert_was_delivered_sends_it_after_the_restart()
    {
        LiveHarness h = SignalDay();
        h.Notifier.FailWhen = m => m.Kind == NotificationKind.Signal;
        using var crash = new CancellationTokenSource();
        Task first = h.NewSession().RunDayAsync(LiveDay.Date, crash.Token);
        await h.Clock.RunUntilAsync(first, At("09:50"));
        await crash.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Empty(h.Texts(NotificationKind.Signal));
        Assert.Single(h.Journal.Of(JournalKind.AlertFailed));
        h.Notifier.FailWhen = null;

        await h.RunDayAsync(h.NewSession());

        Assert.Single(h.Texts(NotificationKind.Signal));
        Assert.Single(h.Journal.Of(JournalKind.TradeOpened));
        Assert.Equal(1m, h.ClosedTrade()!.ResultInR);
    }

    [Theory]
    [InlineData("t1")]
    [InlineData("stop")]
    [InlineData("time")]
    public async Task Test26_a_recorded_day_replayed_live_gives_the_same_signal_and_exit_as_the_backtester(string scenario)
    {
        Func<DateTimeOffset, decimal> price = scenario switch
        {
            "t1" => LiveDay.Steps(("10:22", 25_960m)),
            "stop" => LiveDay.Steps(("09:58", 25_840m)),
            _ => LiveDay.Steps(("15:14", 25_912m)),
        };
        List<Candle> day = LiveDay.Nifty(LiveDay.SignalAt0940(), price);
        var live = new LiveHarness(day, price, options: Fast());

        await live.RunDayAsync();
        Application.Backtesting.BacktestResult backtest = await LiveHarness.BacktestAsync(day, live.Settings);

        Application.Backtesting.BacktestTrade expected = Assert.Single(backtest.Trades);
        Assert.Equal(expected.Signal, live.Payload<TradeOpenedPayload>(JournalKind.TradeOpened).Signal);
        ExitFill actual = live.Payload<ExitRecordedPayload>(JournalKind.ExitRecorded).Fill;
        Assert.Equal((expected.ExitReason, expected.ExitLevel, expected.ResultInR), (actual.Reason, actual.Level, actual.ResultInR));
        Assert.Equal(expected.ResultInR, live.ClosedTrade()!.ResultInR);
    }

    [Fact]
    public async Task Test26_a_day_with_no_signal_has_no_trade_in_both()
    {
        List<Candle> day = LiveDay.Nifty(minutePrice: LiveDay.Steps());
        var live = new LiveHarness(day);

        await live.RunDayAsync();
        Application.Backtesting.BacktestResult backtest = await LiveHarness.BacktestAsync(day, live.Settings);

        Assert.Empty(backtest.Signals);
        Assert.Empty(live.Journal.Of(JournalKind.TradeOpened));
    }

    [Fact]
    public async Task The_kill_switch_stops_new_entries_and_a_signal_that_formed_meanwhile_is_missed_on_resume()
    {
        LiveHarness h = SignalDay();
        Task day = h.NewSession().RunDayAsync(LiveDay.Date, CancellationToken.None);

        await h.Clock.RunUntilAsync(day, At("09:32"));
        h.Kill.Trigger("test");
        await h.Clock.RunUntilAsync(day, At("10:00"));
        Assert.Empty(h.Texts(NotificationKind.Signal));   // the 09:40 signal was not taken while entries were off
        Assert.True(h.Snapshot.Current!.Halted);
        h.Kill.Reset();
        await h.Clock.RunAsync(day);

        Assert.Contains("Kill switch on", h.Texts(NotificationKind.Warning).First(), StringComparison.Ordinal);
        Assert.Contains("missed", h.Texts(NotificationKind.Warning).Last(), StringComparison.Ordinal);
        Assert.Empty(h.Journal.Of(JournalKind.TradeOpened));
        Assert.Equal(2, h.Journal.Of(JournalKind.KillSwitch).Count());
    }

    [Fact]
    public async Task A_kill_switch_left_on_to_the_cutoff_says_so_instead_of_no_signal()
    {
        var h = new LiveHarness(LiveDay.Nifty());
        Task day = h.NewSession().RunDayAsync(LiveDay.Date, CancellationToken.None);
        await h.Clock.RunUntilAsync(day, At("09:20"));
        h.Kill.Trigger("test");

        await h.Clock.RunAsync(day);

        Assert.Equal("14:00 · kill switch was on, no entries today", Assert.Single(h.Texts(NotificationKind.NoTrade)));
    }

    [Fact]
    public async Task A_stale_price_feed_during_an_open_trade_alerts_once_per_outage()
    {
        LiveHarness h = SignalDay(LiveDay.Steps(), new LiveOptions { DataProviderName = "Fyers" });
        h.Quotes.IndexDown = t => t >= At("10:00") && t < At("10:02");

        await h.RunDayAsync();

        Assert.Single(h.Texts(NotificationKind.Warning), w => w.StartsWith("Price feed stale for 30 s", StringComparison.Ordinal));
        Assert.Single(h.Texts(NotificationKind.Warning), w => w.StartsWith("Price feed: 3 failures in a row", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_message_that_fails_twice_is_retried_and_delivered_once()
    {
        var h = new LiveHarness(LiveDay.Nifty());
        h.Notifier.FailNext(2);

        await h.RunDayAsync();

        Assert.Single(h.Texts(NotificationKind.Startup));
        Assert.Empty(h.Journal.Of(JournalKind.AlertFailed));
    }

    [Fact]
    public async Task A_message_that_keeps_failing_is_journaled_and_the_day_carries_on()
    {
        var h = new LiveHarness(LiveDay.Nifty());
        h.Notifier.FailNext(3);

        await h.RunDayAsync();

        Assert.Empty(h.Texts(NotificationKind.Startup));
        JournalEntry failed = Assert.Single(h.Journal.Of(JournalKind.AlertFailed));
        Assert.Contains("not delivered after 3 attempts", failed.Summary, StringComparison.Ordinal);
        Assert.Single(h.Texts(NotificationKind.Range));
        Assert.Single(h.Texts(NotificationKind.Summary));
    }

    [Fact]
    public async Task When_the_catalog_is_down_the_alert_still_goes_out_with_the_index_levels_and_the_trade_is_managed()
    {
        LiveHarness h = SignalDay();
        h.Catalog.Fail = true;

        await h.RunDayAsync();

        string signal = Assert.Single(h.Texts(NotificationKind.Signal));
        Assert.Contains("Option: could not be selected (catalog down); trade the index levels above", signal, StringComparison.Ordinal);
        Assert.Contains("SL 25,840 · T1 25,960", signal, StringComparison.Ordinal);
        Assert.Equal("NIFTY T1 hit at 25,960 (10:22) · +1.0R · book now", Assert.Single(h.Texts(NotificationKind.Exit)));
        Assert.Single(h.Journal.Of(JournalKind.Warning));
    }

    [Fact]
    public async Task When_the_option_price_is_unavailable_the_alert_names_the_option_and_says_so()
    {
        LiveHarness h = SignalDay();
        h.Quotes.OptionQuote = null;

        await h.RunDayAsync();

        string signal = Assert.Single(h.Texts(NotificationKind.Signal));
        Assert.Contains("Option: NIFTY 25850 CE · exp 29 Dec · price unavailable (no option quote); trade the index levels above", signal, StringComparison.Ordinal);
        Assert.DoesNotContain("Premium est.", signal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_provider_delta_the_default_is_used_and_labelled()
    {
        LiveHarness h = SignalDay();
        h.Quotes.OptionQuote = i => new Quote(i, 182.50m, h.Clock.GetUtcNow());

        await h.RunDayAsync();

        Assert.Contains("Premium est. (Δ 0.65 default): SL ~143.50 · T1 ~221.50", Assert.Single(h.Texts(NotificationKind.Signal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_month_summary_includes_earlier_trades_from_the_journal()
    {
        LiveHarness h = SignalDay();
        foreach ((int day, decimal r) in new[] { (1, 1m), (2, -1m) })
        {
            await h.Journal.AppendAsync(
                new JournalEntry(new DateOnly(2026, 12, day), At("15:00"), JournalKind.TradeClosed, $"closed:2026-12-{day:D2}", "earlier", JournalJson.Serialize(new ClosedTrade("NIFTY", Direction.Upside, r > 0 ? ExitReason.T1 : ExitReason.Stop, r))),
                CancellationToken.None);
        }

        await h.RunDayAsync();

        Assert.EndsWith("Month so far: 3 trades · 2 W / 1 L · +1.0R", Assert.Single(h.Texts(NotificationKind.Summary)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Runners_mode_reports_each_step_and_a_restart_in_the_middle_keeps_the_partial_exit()
    {
        var settings = new OrbSettings { Underlyings = [new UnderlyingSetting(Underlying.Nifty)], ExitMode = ExitMode.Runners };
        LiveHarness h = SignalDay(LiveDay.Steps(("10:00", 25_960m), ("10:30", 26_020m), ("11:00", 26_080m)), Fast(lots: 2), settings);
        using var crash = new CancellationTokenSource();
        Task first = h.NewSession().RunDayAsync(LiveDay.Date, crash.Token);
        await h.Clock.RunUntilAsync(first, At("10:15"));   // half is out, the stop is at entry
        await crash.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        await h.RunDayAsync(h.NewSession());

        Assert.Equal(
            [
                "NIFTY T1 hit at 25,960 (10:00) · +1.0R on half · option LTP 182.50 · book half, stop moved to entry",
                "NIFTY T2 reached at 26,020 (10:30) · stop moved to T1 (25,960)",
                "NIFTY T3 hit at 26,080 (11:00) · +3.0R · option LTP 182.50 · book the rest",
            ],
            h.Texts(NotificationKind.Exit).ToArray());
        Assert.Equal(2m, h.ClosedTrade()!.ResultInR);
        Assert.Contains("Book half at T1", Assert.Single(h.Texts(NotificationKind.Signal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_status_snapshot_shows_ranges_arming_and_the_open_trade()
    {
        LiveHarness h = SignalDay(LiveDay.Steps());
        Task day = h.NewSession().RunDayAsync(LiveDay.Date, CancellationToken.None);

        await h.Clock.RunUntilAsync(day, At("10:00"));
        string status = StatusComposer.Compose(h.Snapshot.Current);
        await h.Clock.RunAsync(day);

        Assert.Contains("Tue 22 Dec · TradeOpen", status, StringComparison.Ordinal);
        Assert.Contains("NIFTY: H 25,880 · L 25,800 · M 25,840", status, StringComparison.Ordinal);
        Assert.Contains("Open trade: NIFTY CE · entry 25,900 · SL 25,840 · T1 25,960 · T2 26,020 · T3 26,080", status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_underlyings_signalling_on_the_same_close_trade_only_NIFTY()
    {
        var both = new OrbSettings();
        List<Candle> nifty = LiveDay.Nifty(LiveDay.SignalAt0940());
        List<Candle> sensex = LiveDay.Nifty(null, null, Underlying.Sensex);
        // SENSEX on its own scale: range 84,000-84,300, two closes above it.
        sensex = sensex.Where(c => c.Instrument.Underlying != Underlying.Sensex || false).ToList();
        sensex.AddRange(
        [
            Days.Range(Underlying.Sensex, LiveDay.Date, 84_300m, 84_000m),
            Days.Five(Underlying.Sensex, LiveDay.Date, "09:30", 84_320m),
            Days.Five(Underlying.Sensex, LiveDay.Date, "09:35", 84_350m),
        ]);
        var h = new LiveHarness([.. nifty, .. sensex], LiveDay.Steps(("10:22", 25_960m)), settings: both);
        h.Candles.Withheld.UnionWith(Enumerable.Empty<(string, CandleInterval, string)>());

        Task day = h.NewSession().RunDayAsync(LiveDay.Date, CancellationToken.None);
        await h.Clock.RunUntilAsync(day, At("09:50"));

        Assert.Equal("NIFTY", Assert.Single(h.Journal.Of(JournalKind.TradeOpened)).Summary.Split(' ')[0]);
        Assert.Single(h.Journal.Of(JournalKind.SignalSuperseded));
        await h.Clock.RunAsync(day);
    }
}
