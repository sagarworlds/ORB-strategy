using OrbBot.Application.Execution;
using OrbBot.Application.Live;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;
using OrbBot.Core.Time;

namespace OrbBot.Application.Tests.Live;

/// <summary>Real-order handling against a fake broker: the protective stop, lost answers and never being left short (spec section 8).</summary>
public sealed class LiveOrderTests
{
    private const string Buy = "place Buy Limit 1";
    private const string Stop = "place Sell StopLimit 1";
    private const string Sell = "place Sell Market 1";

    private static DateTimeOffset At(string hm) => Ist.At(LiveDay.Date, TimeOnly.Parse(hm, System.Globalization.CultureInfo.InvariantCulture));

    private static ExecutionOptions Orders() => new() { ProtectiveStopBufferPercent = 10m, ProtectiveStopLimitPercent = 5m };

    private static (LiveHarness Harness, FakeBroker Broker) LiveTrading(Func<DateTimeOffset, decimal>? index = null, int lots = 1, OrbSettings? settings = null, ExecutionOptions? orders = null)
    {
        Func<DateTimeOffset, decimal> price = index ?? LiveDay.Steps(("10:22", 25_960m));
        var h = new LiveHarness(LiveDay.Nifty(LiveDay.SignalAt0940()), price, settings: settings, options: PaperTradingTests.Paper(lots, ExecutionMode.Live));
        PaperTradingTests.OptionFollowsIndex(h, price);
        h.Orders = orders ?? Orders();
        var broker = new FakeBroker(h.Quotes);
        h.Executor = broker;
        return (h, broker);
    }

    private static IEnumerable<string> Warnings(LiveHarness h) => h.Texts(NotificationKind.Warning);

    /// <summary>Runs until a time, lets the test interfere, then finishes the day.</summary>
    private static async Task RunWithAsync(LiveHarness h, string hm, Action interfere)
    {
        Task day = h.NewSession().RunDayAsync(LiveDay.Date, CancellationToken.None);
        await h.Clock.RunUntilAsync(day, At(hm));
        interfere();
        await h.Clock.RunAsync(day);
        await day;
    }

    [Fact]
    public async Task A_live_trade_buys_rests_a_protective_stop_cancels_it_and_then_sells()
    {
        (LiveHarness h, FakeBroker broker) = LiveTrading();

        await h.RunDayAsync();

        Assert.Equal([Buy, Stop, "cancel", Sell], broker.Log);
        Assert.Empty(broker.Hazards);
        Assert.Equal(0, broker.Held);
        Assert.Equal(0, broker.IndexReadsBeforeStop);   // sent with the fill, not after a price read that could hang

        // Option 182.50 at entry, delta 0.65, index stop 60 points below: estimated 143.50. 10% under is 129.15, and the
        // limit 5% under that is 122.6925, rounded down to the 0.05 tick.
        OrderRequest stop = broker.Placed[1];
        Assert.Equal((129.15m, 122.65m, OrderSide.Sell), (stop.TriggerPrice, stop.LimitPrice, stop.Side));
        Assert.Equal("ORB-20261222-NIFTY-0940-STOP0", stop.ClientOrderId);

        Assert.Single(h.Journal.Of(JournalKind.LiveTradeClosed));
        Assert.Empty(h.Journal.Of(JournalKind.PaperTradeClosed));
        Assert.Contains("LIVE · protective stop resting: sell 1 lot NIFTY 25850 CE if it trades at 129.15 (limit 122.65)", h.Texts(NotificationKind.Info));
        Assert.Contains("Live: +Rs ", h.Texts(NotificationKind.Summary).Single(), StringComparison.Ordinal);
        Assert.Empty(Warnings(h));
    }

    [Fact]
    public async Task The_protective_stop_follows_a_part_exit_and_a_moved_stop()
    {
        var settings = new OrbSettings { Underlyings = [new UnderlyingSetting(Underlying.Nifty)], ExitMode = ExitMode.Runners };
        (LiveHarness h, FakeBroker broker) = LiveTrading(LiveDay.Steps(("10:00", 25_960m), ("10:30", 26_020m), ("11:00", 26_080m)), lots: 2, settings: settings);

        await h.RunDayAsync();

        Assert.Empty(broker.Hazards);
        Assert.Equal(0, broker.Held);
        OrderRequest[] stops = broker.Placed.Where(o => o.Type == OrderType.StopLimit).ToArray();
        Assert.Equal(2, stops[0].Lots);
        Assert.All(stops.Skip(1), s => Assert.Equal(1, s.Lots));
        Assert.True(stops.Length >= 3, "one for the entry, one after the part exit, one after the stop moved");
        Assert.True(stops[^1].TriggerPrice > stops[0].TriggerPrice);
        Assert.Single(h.Journal.Of(JournalKind.LiveTradeClosed));
    }

    [Fact]
    public async Task A_stop_that_triggers_at_the_broker_is_recorded_as_the_sale_and_nothing_more_is_sold()
    {
        (LiveHarness h, FakeBroker broker) = LiveTrading(LiveDay.Steps(("12:00", 25_960m)));

        await RunWithAsync(h, "10:00", broker.TriggerStop);

        Assert.Equal([Buy, Stop], broker.Log);
        Assert.Empty(broker.Hazards);
        Assert.Contains("LIVE · the protective stop sold 1 lot NIFTY 25850 CE @ 122.65", h.Texts(NotificationKind.Exit));
        RupeeResult result = h.Payload<RupeeResult>(JournalKind.LiveTradeClosed);
        Assert.Equal(122.65m, result.ExitPrice);
    }

    [Fact]
    public async Task A_stop_that_cannot_be_cancelled_stops_the_bot_selling()
    {
        (LiveHarness h, FakeBroker broker) = LiveTrading();
        broker.CancelsFail = true;

        await h.RunDayAsync();

        Assert.DoesNotContain(Sell, broker.Log);
        Assert.Empty(broker.Hazards);
        Assert.Equal(1, broker.Held);
        Assert.Contains("LIVE · not selling yet: the protective stop could not be cancelled. Check your positions now", Warnings(h));
    }

    [Fact]
    public async Task A_lost_entry_answer_is_looked_up_never_re_sent_and_then_protected_and_sold()
    {
        (LiveHarness h, FakeBroker broker) = LiveTrading();
        broker.LoseEntryAnswer = true;

        await h.RunDayAsync();

        Assert.Equal([Buy, Stop, "cancel", Sell], broker.Log);
        Assert.Empty(broker.Hazards);
        Assert.Contains(Warnings(h), w => w.Contains("has no answer yet", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_entry_that_can_never_be_looked_up_sells_nothing_and_says_so()
    {
        (LiveHarness h, FakeBroker broker) = LiveTrading();
        broker.LoseEntryAnswer = true;
        broker.LookupsFail = true;

        await h.RunDayAsync();

        Assert.Equal([Buy], broker.Log);
        Assert.Contains(Warnings(h), w => w.Contains("the entry was never confirmed", StringComparison.Ordinal));
        Assert.Single(Warnings(h), w => w.Contains("has no answer yet", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_restart_mid_trade_keeps_the_one_stop_and_never_buys_again()
    {
        (LiveHarness h, FakeBroker broker) = LiveTrading(LiveDay.Steps(("12:00", 25_960m)));
        using var crash = new CancellationTokenSource();
        Task first = h.NewSession().RunDayAsync(LiveDay.Date, crash.Token);
        await h.Clock.RunUntilAsync(first, At("10:00"));
        await crash.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        await h.RunDayAsync();

        Assert.Equal([Buy, Stop, "cancel", Sell], broker.Log);
        Assert.Empty(broker.Hazards);
        Assert.Empty(Warnings(h));
    }

    [Fact]
    public async Task The_owners_own_positions_in_the_account_neither_halt_the_bot_nor_get_sold()
    {
        (LiveHarness h, FakeBroker broker) = LiveTrading();
        var other = new Contract(new InstrumentRef(Underlying.Nifty, InstrumentKind.Option, new DateOnly(2026, 12, 29), 25_000m, OptionRight.Put), 75, 0.05m);
        broker.OwnersPositions.Add(new Position(other, 4, 90m));

        await h.RunDayAsync();

        Assert.Equal([Buy, Stop, "cancel", Sell], broker.Log);
        Assert.Empty(Warnings(h));
    }

    [Fact]
    public async Task A_position_closed_by_hand_cancels_the_stop_and_nothing_is_sold()
    {
        (LiveHarness h, FakeBroker broker) = LiveTrading(LiveDay.Steps(("12:00", 25_960m)));

        await RunWithAsync(h, "10:00", () => broker.CloseByHand());

        Assert.Equal([Buy, Stop, "cancel"], broker.Log);
        Assert.Null(broker.RestingStop);
        Assert.Empty(broker.Hazards);
        Assert.Contains(Warnings(h), w => w.Contains("so the stop is being cancelled", StringComparison.Ordinal));
        Assert.Contains("LIVE · not selling yet: the broker shows nothing to sell. Check your positions now", Warnings(h));
    }

    [Fact]
    public async Task Positions_that_cannot_be_read_stop_a_sale_rather_than_risk_a_short()
    {
        (LiveHarness h, FakeBroker broker) = LiveTrading();

        await RunWithAsync(h, "10:00", () => broker.PositionsFail = true);

        Assert.DoesNotContain(Sell, broker.Log);
        Assert.Contains("LIVE · not selling yet: the open positions could not be read. Check your positions now", Warnings(h));
    }

    [Fact]
    public async Task A_refused_protective_stop_is_reported_once_and_the_bot_still_exits()
    {
        (LiveHarness h, FakeBroker broker) = LiveTrading();
        broker.RejectStops = true;

        await h.RunDayAsync();

        Assert.Equal([Buy, Stop, Sell], broker.Log);
        Assert.Single(Warnings(h), w => w.StartsWith("LIVE · no protective stop is confirmed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_no_protective_stop_configured_the_live_trade_is_just_a_buy_and_a_sell()
    {
        (LiveHarness h, FakeBroker broker) = LiveTrading(orders: new ExecutionOptions { ProtectiveStop = false });

        await h.RunDayAsync();

        Assert.Equal([Buy, Sell], broker.Log);
    }

    [Fact]
    public async Task The_time_exit_sells_at_1515_even_when_the_index_feed_is_down()
    {
        (LiveHarness h, FakeBroker broker) = LiveTrading(LiveDay.Steps(("09:42", 25_900m)));
        h.Quotes.IndexDown = _ => true;   // not one index price after the entry: the stop must not wait for one

        await h.RunDayAsync();

        Assert.Equal([Buy, Stop, "cancel", Sell], broker.Log);
        Assert.Equal(0, broker.Held);
        Assert.Empty(broker.Hazards);
    }

    [Fact]
    public async Task The_kill_switch_sells_at_once_even_when_the_index_feed_is_down()
    {
        (LiveHarness h, FakeBroker broker) = LiveTrading(LiveDay.Steps(("09:42", 25_900m)));
        h.Quotes.IndexDown = now => now >= At("10:00");
        Task day = h.NewSession().RunDayAsync(LiveDay.Date, CancellationToken.None);
        await h.Clock.RunUntilAsync(day, At("10:05"));

        h.Kill.Trigger("test");
        await h.Clock.RunUntilAsync(day, At("10:06"));

        Assert.Equal([Buy, Stop, "cancel", Sell], broker.Log);
        Assert.Equal(0, broker.Held);
        await h.Clock.RunAsync(day);
        await day;
    }

    [Fact]
    public async Task A_sale_with_no_answer_is_never_sent_again_and_the_owner_is_told_once()
    {
        (LiveHarness h, FakeBroker broker) = LiveTrading(LiveDay.Steps(("09:42", 25_900m)));
        h.Quotes.IndexDown = _ => true;   // so the time exit is retried on every poll until the summary
        broker.LoseSaleAnswer = true;
        broker.LookupsFail = true;

        await h.RunDayAsync();

        Assert.Single(broker.Log, Sell);
        Assert.Empty(broker.Hazards);
        Assert.Single(Warnings(h), w => w.Contains("has no answer yet", StringComparison.Ordinal));
        Assert.Single(Warnings(h), w => w.Contains("unaccounted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_crash_between_sending_and_hearing_back_never_sends_the_entry_twice()
    {
        (LiveHarness h, FakeBroker broker) = LiveTrading(LiveDay.Steps(("12:00", 25_960m)));
        broker.CrashAfterTakingEntry = true;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.RunDayAsync());
        broker.CrashAfterTakingEntry = false;

        await h.RunDayAsync();

        Assert.Single(broker.Placed, o => o.Side == OrderSide.Buy);
        Assert.Empty(broker.Hazards);
        Assert.Equal(0, broker.Held);   // found, protected and sold at the exit
    }

    [Fact]
    public async Task Only_what_the_broker_still_holds_is_sold()
    {
        (LiveHarness h, FakeBroker broker) = LiveTrading(lots: 2, orders: new ExecutionOptions { ProtectiveStop = false });

        await RunWithAsync(h, "10:00", () => broker.CloseByHand(1));

        Assert.Equal(["place Buy Limit 2", Sell], broker.Log);
        Assert.Empty(broker.Hazards);
        Assert.Equal(0, broker.Held);
    }

    [Fact]
    public async Task An_exit_the_bot_died_before_selling_is_sold_after_the_restart()
    {
        (LiveHarness h, FakeBroker broker) = LiveTrading();
        broker.CrashBeforeTakingSale = true;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.RunDayAsync());
        Assert.Equal(1, broker.Held);
        broker.CrashBeforeTakingSale = false;

        await h.RunDayAsync();

        Assert.Equal(0, broker.Held);
        Assert.Empty(broker.Hazards);
        Assert.Single(broker.Placed, o => o.Type == OrderType.Market);
        Assert.Single(h.Journal.Of(JournalKind.LiveTradeClosed));
    }

    [Fact]
    public async Task A_stop_that_triggered_while_the_bot_was_down_is_reported_after_the_restart()
    {
        (LiveHarness h, FakeBroker broker) = LiveTrading(LiveDay.Steps(("12:00", 25_960m)));
        using var crash = new CancellationTokenSource();
        Task first = h.NewSession().RunDayAsync(LiveDay.Date, crash.Token);
        await h.Clock.RunUntilAsync(first, At("10:00"));
        await crash.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        broker.TriggerStop();

        await h.RunDayAsync();

        Assert.Equal([Buy, Stop], broker.Log);
        Assert.Empty(broker.Hazards);
        Assert.Contains("LIVE · the protective stop sold 1 lot NIFTY 25850 CE @ 122.65", h.Texts(NotificationKind.Exit));
        Assert.Single(h.Journal.Of(JournalKind.LiveTradeClosed));
    }

    [Fact]
    public async Task A_stop_the_broker_takes_back_is_reported()
    {
        (LiveHarness h, FakeBroker broker) = LiveTrading(LiveDay.Steps(("12:00", 25_960m)));

        await RunWithAsync(h, "10:00", broker.RejectRestingStop);

        Assert.Equal([Buy, Stop, Sell], broker.Log);
        Assert.Single(Warnings(h), w => w.StartsWith("LIVE · no protective stop is confirmed", StringComparison.Ordinal));
    }
}
