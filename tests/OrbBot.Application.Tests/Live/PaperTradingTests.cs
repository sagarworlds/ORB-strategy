using OrbBot.Application.Execution;
using OrbBot.Application.Live;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;
using OrbBot.Core.Time;

namespace OrbBot.Application.Tests.Live;

/// <summary>Paper trading through the live orchestrator: sizing, simulated orders, restart safety and the kill switch (spec sections 8 and 10).</summary>
public sealed class PaperTradingTests
{
    private static DateTimeOffset At(string hm) => Ist.At(LiveDay.Date, TimeOnly.Parse(hm, System.Globalization.CultureInfo.InvariantCulture));

    internal static LiveOptions Paper(int lots = 1, ExecutionMode mode = ExecutionMode.Paper) => new()
    {
        DataProviderName = "Fyers",
        OrdersLabel = mode == ExecutionMode.Paper ? "paper" : "off",
        Mode = mode,
        ExitOnKillSwitch = mode != ExecutionMode.AlertsOnly,
        PricePollInterval = TimeSpan.FromSeconds(15),
        Lots = lots,
    };

    /// <summary>The option moves 0.65 for every index point from 182.50 at 25,900, which is what the premium estimate assumes.</summary>
    internal static void OptionFollowsIndex(LiveHarness h, Func<DateTimeOffset, decimal> index) =>
        h.Quotes.OptionQuote = i => new Quote(i, 182.50m + (0.65m * (index(h.Clock.GetUtcNow()) - 25_900m)), h.Clock.GetUtcNow(), 0.65m);

    private static LiveHarness PaperDay(Func<DateTimeOffset, decimal>? index = null, LiveOptions? options = null, OrbSettings? settings = null, ExecutionOptions? orders = null)
    {
        Func<DateTimeOffset, decimal> price = index ?? LiveDay.Steps(("10:22", 25_960m));
        var h = new LiveHarness(LiveDay.Nifty(LiveDay.SignalAt0940()), price, settings: settings, options: options ?? Paper());
        OptionFollowsIndex(h, price);
        if (orders is not null)
        {
            h.Orders = orders;
        }

        return h;
    }

    /// <summary>The orders actually placed. A skipped order is also an OrderEvent entry, but with no payload.</summary>
    /// <summary>The simulated-sale messages, which go out as exit messages right after the exit alert.</summary>
    private static IEnumerable<string> Paper(LiveHarness h) => h.Texts(NotificationKind.Exit).Where(t => t.StartsWith("PAPER", StringComparison.Ordinal));

    private static IEnumerable<OrderEventPayload> OrdersIn(LiveHarness h) => h.Journal.Of(JournalKind.OrderEvent).Where(e => e.PayloadJson is not null).Select(e => JournalJson.Deserialize<OrderEventPayload>(e.PayloadJson!));

    [Fact]
    public async Task A_T1_day_places_a_marketable_limit_buy_and_a_market_sell_and_reports_the_rupee_result()
    {
        LiveHarness h = PaperDay();

        await h.RunDayAsync();

        OrderEventPayload[] orders = OrdersIn(h).ToArray();
        Assert.Equal(["ORB-20261222-NIFTY-0940-BUY", "ORB-20261222-NIFTY-0940-SELL0"], orders.Select(o => o.ClientOrderId).ToArray());
        Assert.All(orders, o => Assert.Equal(OrderStatus.Filled, o.Status));

        // Buy: last 182.50 + 0.5% buffer = 183.4125, rounded UP to the 0.05 tick = 183.45 (a bounded limit above the market).
        Assert.Equal(183.45m, orders[0].LimitPrice);
        Assert.Equal(183.45m, orders[0].FillPrice);

        // Sell at T1: option 182.50 + 0.65 x 60 = 221.50, 0.5% worse = 220.3925, rounded DOWN to the tick = 220.35.
        Assert.Equal(220.35m, orders[1].FillPrice);

        RupeeResult result = h.Payload<RupeeResult>(JournalKind.PaperTradeClosed);
        Assert.Equal(75, result.LotSize);
        Assert.Equal(2_767.50m, result.GrossRupees);   // (220.35 - 183.45) x 75
        Assert.Equal(0m, result.CostRupees);
        Assert.Equal(2_767.50m, result.NetRupees);

        Assert.Equal("PAPER · bought 1 lot (75 units) NIFTY 25850 CE @ 183.45 (limit 183.45) · Rs 13,759 in", Assert.Single(h.Texts(NotificationKind.Info)));
        Assert.Equal("PAPER · sold 1 lot NIFTY 25850 CE @ 220.35 (T1) · result +Rs 2,768 (gross +Rs 2,768, costs Rs 0)", Paper(h).Single());
        Assert.Contains("Paper: +Rs 2,768 today (NIFTY 25850 CE, 1 lot) · month so far: 1 trade · +Rs 2,768", h.Texts(NotificationKind.Summary).Single(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Costs_are_deducted_from_the_paper_result()
    {
        LiveHarness h = PaperDay(orders: new ExecutionOptions { CostPerTradeRupees = 100m });

        await h.RunDayAsync();

        RupeeResult result = h.Payload<RupeeResult>(JournalKind.PaperTradeClosed);
        Assert.Equal(2_767.50m, result.GrossRupees);
        Assert.Equal(100m, result.CostRupees);
        Assert.Equal(2_667.50m, result.NetRupees);
    }

    [Fact]
    public async Task A_stop_loss_is_a_negative_rupee_result_with_a_true_minus_sign()
    {
        LiveHarness h = PaperDay(LiveDay.Steps(("09:58", 25_840m)));

        await h.RunDayAsync();

        RupeeResult result = h.Payload<RupeeResult>(JournalKind.PaperTradeClosed);
        Assert.True(result.NetRupees < 0);
        Assert.Contains("result −Rs ", Paper(h).Single(), StringComparison.Ordinal);
        Assert.Contains("Paper: −Rs ", h.Texts(NotificationKind.Summary).Single(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Alerts_only_mode_places_no_order_and_has_no_paper_line()
    {
        LiveHarness h = PaperDay(options: Paper(mode: ExecutionMode.AlertsOnly));

        await h.RunDayAsync();

        Assert.Empty(OrdersIn(h));
        Assert.Empty(h.Journal.Of(JournalKind.PaperTradeClosed));
        Assert.Empty(h.Texts(NotificationKind.Info));
        Assert.DoesNotContain("Paper:", h.Texts(NotificationKind.Summary).Single(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Test35_lot_sizing_respects_the_max_loss_per_trade()
    {
        // Loss per lot at the stop = 0.65 x 60 x 75 + 100 costs = 3,025. A 7,000 limit affords 2 lots of the 3 configured.
        LiveHarness h = PaperDay(options: Paper(lots: 3), orders: new ExecutionOptions { MaxLossPerTradeRupees = 7_000m, CostPerTradeRupees = 100m });

        await h.RunDayAsync();

        OrderEventPayload buy = OrdersIn(h).First(o => o.Side == OrderSide.Buy);
        Assert.Equal(2, buy.Lots);
        Assert.Equal(2, h.Payload<RupeeResult>(JournalKind.PaperTradeClosed).Lots);
        Assert.Equal(2, h.Payload<TradeOpenedPayload>(JournalKind.TradeOpened).Lots);
    }

    [Fact]
    public async Task Test35_a_limit_too_small_for_even_one_lot_places_no_order_but_the_signal_is_still_alerted()
    {
        LiveHarness h = PaperDay(orders: new ExecutionOptions { MaxLossPerTradeRupees = 3_000m, CostPerTradeRupees = 100m });

        await h.RunDayAsync();

        Assert.Single(h.Texts(NotificationKind.Signal));
        Assert.Empty(OrdersIn(h));
        Assert.Empty(h.Journal.Of(JournalKind.PaperTradeClosed));
        string warning = Assert.Single(h.Texts(NotificationKind.Warning));
        Assert.Equal("PAPER · no order for this signal: the estimated loss per lot at the stop is Rs 3,025 but your limit is Rs 3,000", warning);
                Assert.Contains("no paper trade today", h.Texts(NotificationKind.Summary).Single(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_daily_loss_limit_also_limits_the_one_trade()
    {
        LiveHarness h = PaperDay(options: Paper(lots: 3), orders: new ExecutionOptions { MaxLossPerTradeRupees = 10_000m, MaxDailyLossRupees = 3_100m, CostPerTradeRupees = 100m });

        await h.RunDayAsync();

        Assert.Equal(1, OrdersIn(h).First(o => o.Side == OrderSide.Buy).Lots);
    }

    [Fact]
    public async Task When_the_catalog_has_no_lot_size_the_configured_one_is_used()
    {
        LiveHarness h = PaperDay(orders: new ExecutionOptions { LotSizes = new Dictionary<string, int> { ["NIFTY"] = 75 }, OptionTickSize = 0.05m });
        h.Catalog.ContractUnavailable = true;

        await h.RunDayAsync();

        OrderEventPayload buy = OrdersIn(h).First(o => o.Side == OrderSide.Buy);
        Assert.Equal(75, buy.Contract.LotSize);
        Assert.Equal(OrderStatus.Filled, buy.Status);
    }

    [Fact]
    public async Task The_catalog_wins_over_the_configured_lot_size()
    {
        LiveHarness h = PaperDay(orders: new ExecutionOptions { LotSizes = new Dictionary<string, int> { ["NIFTY"] = 50 } });
        h.Catalog.LotSize = 75;

        await h.RunDayAsync();

        Assert.Equal(75, OrdersIn(h).First().Contract.LotSize);
    }

    [Fact]
    public async Task With_no_lot_size_anywhere_no_order_is_placed_and_the_owner_is_told_what_to_set()
    {
        LiveHarness h = PaperDay();
        h.Catalog.ContractUnavailable = true;

        await h.RunDayAsync();

        Assert.Empty(OrdersIn(h));
        Assert.Single(h.Texts(NotificationKind.Signal));
        Assert.Contains("set Execution:LotSizes:NIFTY", Assert.Single(h.Texts(NotificationKind.Warning)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_an_option_price_no_order_is_placed()
    {
        LiveHarness h = PaperDay();
        h.Quotes.OptionQuote = null;

        await h.RunDayAsync();

        Assert.Empty(OrdersIn(h));
        Assert.Contains("the option's price is unavailable", Assert.Single(h.Texts(NotificationKind.Warning)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_entry_that_never_becomes_marketable_is_cancelled_after_the_timeout_and_nothing_is_open()
    {
        LiveHarness h = PaperDay();
        int calls = 0;

        // The plan sees 182.50; by the time the order is placed the option has run away to 200, far above the 183.45 limit.
        h.Quotes.OptionQuote = i => new Quote(i, ++calls == 1 ? 182.50m : 200m, h.Clock.GetUtcNow(), 0.65m);

        await h.RunDayAsync();

        OrderEventPayload buy = Assert.Single(OrdersIn(h));
        Assert.Equal(OrderStatus.Unfilled, buy.Status);
        Assert.Empty(h.Journal.Of(JournalKind.PaperTradeClosed));
        Assert.Contains(h.Texts(NotificationKind.Info), t => t.Contains("not filled", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Test36_a_restart_mid_trade_never_sends_a_second_order()
    {
        LiveHarness h = PaperDay();
        using var crash = new CancellationTokenSource();
        Task first = h.NewSession().RunDayAsync(LiveDay.Date, crash.Token);
        await h.Clock.RunUntilAsync(first, At("10:00"));
        await crash.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Single(OrdersIn(h));

        await h.RunDayAsync(h.NewSession());

        Assert.Equal(["ORB-20261222-NIFTY-0940-BUY", "ORB-20261222-NIFTY-0940-SELL0"], OrdersIn(h).Select(o => o.ClientOrderId).ToArray());
        Assert.Single(h.Journal.Of(JournalKind.PaperTradeClosed));
        Assert.Equal(1, h.Texts(NotificationKind.Info).Count(t => t.StartsWith("PAPER · bought", StringComparison.Ordinal)));
        Assert.Single(Paper(h));
    }

    [Fact]
    public async Task Test36_asking_for_the_same_entry_twice_places_one_order()
    {
        LiveHarness h = PaperDay();
        await h.RunDayAsync();
        Signal signal = h.Payload<TradeOpenedPayload>(JournalKind.TradeOpened).Signal;
        h.NewSession();
        IExecutionGateway gateway = h.LastGateway!;
        var plan = new OptionPlan(InstrumentRef.Spot(Underlying.Nifty), null, null, null);
        int before = OrdersIn(h).Count();

        await gateway.EnterAsync(signal, plan, 1, LiveDay.Date, CancellationToken.None);
        await gateway.EnterAsync(signal, plan, 1, LiveDay.Date, CancellationToken.None);

        Assert.Equal(before, OrdersIn(h).Count());
    }

    [Fact]
    public async Task A_restart_long_after_the_signal_does_not_enter_a_trade_the_owner_was_not_alerted_about_at_that_price()
    {
        // The crash happened after the trade was journaled and alerted but before the order went out.
        LiveHarness h = PaperDay();
        await h.RunDayAsync();
        var journal = new InMemoryJournal();
        foreach (JournalEntry e in h.Journal.All.Where(e => e.Kind is JournalKind.DayStarted or JournalKind.RangeFixed or JournalKind.SignalAccepted or JournalKind.TradeOpened or JournalKind.AlertSent))
        {
            await journal.AppendAsync(e, CancellationToken.None);
        }

        LiveHarness restarted = PaperDay(options: Paper());
        foreach (JournalEntry e in journal.All)
        {
            await restarted.Journal.AppendAsync(e, CancellationToken.None);
        }

        Signal signal = restarted.Payload<TradeOpenedPayload>(JournalKind.TradeOpened).Signal;
        await restarted.Clock.RunAsync(restarted.Clock.DelayUntilAsync(signal.CompletedAt + TimeSpan.FromMinutes(5), CancellationToken.None));
        restarted.NewSession();
        OptionPlan plan = await new OptionPlanner(restarted.Catalog, restarted.Quotes, restarted.Settings, Microsoft.Extensions.Logging.Abstractions.NullLogger<OptionPlanner>.Instance).PlanAsync(signal, LiveDay.Date, CancellationToken.None);

        await restarted.LastGateway!.EnterAsync(signal, plan, 1, LiveDay.Date, CancellationToken.None);

        Assert.Empty(OrdersIn(restarted));
        JournalEntry skipped = Assert.Single(restarted.Journal.All, e => e.Key?.StartsWith("order-skipped:", StringComparison.Ordinal) == true);
        Assert.Contains("the bot was restarted", skipped.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_kill_switch_exits_an_open_paper_position()
    {
        LiveHarness h = PaperDay(LiveDay.Steps(("12:00", 25_960m)));
        Task day = h.NewSession().RunDayAsync(LiveDay.Date, CancellationToken.None);
        await h.Clock.RunUntilAsync(day, At("10:30"));
        h.Kill.Trigger("test");

        await h.Clock.RunAsync(day);

        OrderEventPayload sell = OrdersIn(h).Single(o => o.Side == OrderSide.Sell);
        Assert.Equal(OrderStatus.Filled, sell.Status);
        Assert.Single(h.Journal.Of(JournalKind.PaperTradeClosed));
        Assert.Contains("(KillSwitch)", Paper(h).Single(), StringComparison.Ordinal);
        Assert.True(h.ClosedTrade() is not null);
    }

    [Fact]
    public async Task In_alerts_only_mode_the_kill_switch_does_not_close_the_alerted_trade()
    {
        LiveHarness h = PaperDay(LiveDay.Steps(("12:00", 25_960m)), Paper(mode: ExecutionMode.AlertsOnly));
        Task day = h.NewSession().RunDayAsync(LiveDay.Date, CancellationToken.None);
        await h.Clock.RunUntilAsync(day, At("10:30"));
        h.Kill.Trigger("test");

        await h.Clock.RunAsync(day);

        Assert.DoesNotContain(h.Texts(NotificationKind.Exit), t => t.Contains("kill switch", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("T1 hit", h.Texts(NotificationKind.Exit).Single(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Runners_mode_sells_in_two_orders_each_with_its_own_stable_id()
    {
        var settings = new OrbSettings { Underlyings = [new UnderlyingSetting(Underlying.Nifty)], ExitMode = ExitMode.Runners };
        LiveHarness h = PaperDay(LiveDay.Steps(("10:00", 25_960m), ("10:30", 26_020m), ("11:00", 26_080m)), Paper(lots: 2), settings);

        await h.RunDayAsync();

        OrderEventPayload[] orders = OrdersIn(h).ToArray();
        Assert.Equal(["ORB-20261222-NIFTY-0940-BUY", "ORB-20261222-NIFTY-0940-SELL0", "ORB-20261222-NIFTY-0940-SELL1"], orders.Select(o => o.ClientOrderId).ToArray());
        Assert.Equal([2, 1, 1], orders.Select(o => o.FilledLots).ToArray());
        Assert.Equal(2, h.Payload<RupeeResult>(JournalKind.PaperTradeClosed).Lots);
        string[] sales = Paper(h).ToArray();
        Assert.Equal(2, sales.Length);
        Assert.Contains("(T1)", sales[0], StringComparison.Ordinal);
        Assert.DoesNotContain("result", sales[0], StringComparison.Ordinal);
        Assert.Contains("result", sales[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Runners_mode_with_a_limit_that_affords_one_lot_is_skipped_because_it_cannot_split()
    {
        var settings = new OrbSettings { Underlyings = [new UnderlyingSetting(Underlying.Nifty)], ExitMode = ExitMode.Runners };
        LiveHarness h = PaperDay(options: Paper(lots: 2), settings: settings, orders: new ExecutionOptions { MaxLossPerTradeRupees = 4_000m, CostPerTradeRupees = 100m });

        await h.RunDayAsync();

        Assert.Empty(OrdersIn(h));
        Assert.Contains("Runners mode needs at least 2 lots", Assert.Single(h.Texts(NotificationKind.Warning)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_normal_restart_raises_no_reconciliation_warning()
    {
        // After a restart the executor is rebuilt from the journal, so the two agree: a normal restart raises no warning.
        LiveHarness h = PaperDay();
        using var crash = new CancellationTokenSource();
        Task first = h.NewSession().RunDayAsync(LiveDay.Date, crash.Token);
        await h.Clock.RunUntilAsync(first, At("10:00"));
        await crash.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        await h.RunDayAsync(h.NewSession());

        Assert.Empty(h.Texts(NotificationKind.Warning));
        Assert.Empty(h.Journal.Of(JournalKind.Error));
    }

    [Fact]
    public async Task A_position_the_executor_has_but_the_journal_does_not_halts_orders_and_warns()
    {
        LiveHarness h = PaperDay();
        var stray = new Contract(new InstrumentRef(Underlying.Nifty, InstrumentKind.Option, new DateOnly(2026, 12, 29), 25_000m, OptionRight.Call), 75, 0.05m);
        h.Executor = new StrayPositionExecutor(new Position(stray, 1, 100m));

        await h.RunDayAsync();

        Assert.Empty(OrdersIn(h));
        Assert.Single(h.Texts(NotificationKind.Signal));    // the alert is the strategy's trade whatever the orders do
        // One warning, not two: the reconciliation alert already says no more orders will be placed.
        Assert.Equal("PAPER · the executor shows 1 open position(s) but the journal shows 0; no more orders will be placed until you check this", Assert.Single(h.Texts(NotificationKind.Warning)));
        Assert.Single(h.Journal.Of(JournalKind.Error));
        Assert.Contains(h.Journal.All, e => e.Key?.StartsWith("order-skipped:", StringComparison.Ordinal) == true && e.Summary.Contains("halted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_exit_that_closes_the_trade_sells_everything_still_held()
    {
        LiveHarness h = PaperDay(LiveDay.Steps(("12:00", 25_960m)), Paper(lots: 2));
        using var crash = new CancellationTokenSource();
        Task first = h.NewSession().RunDayAsync(LiveDay.Date, crash.Token);
        await h.Clock.RunUntilAsync(first, At("10:00"));
        await crash.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Signal signal = h.Payload<TradeOpenedPayload>(JournalKind.TradeOpened).Signal;
        h.NewSession();
        await h.LastGateway!.ReconcileAsync(LiveDay.Date, CancellationToken.None);

        // The engine says one lot exits but that this closes the trade: nothing may be left behind.
        await h.LastGateway.ExitAsync(signal, new ExitFill(ExitReason.Time, 25_900m, At("10:00"), 1, 0m), 0, tradeClosed: true, LiveDay.Date, CancellationToken.None);

        Assert.Equal(2, OrdersIn(h).Single(o => o.Side == OrderSide.Sell).FilledLots);
    }

    /// <summary>An executor that insists it holds a position nobody recorded.</summary>
    private sealed class StrayPositionExecutor(Position stray) : IOrderExecutor
    {
        public Task<OrderResult> PlaceAsync(OrderRequest request, CancellationToken ct) => throw new InvalidOperationException("no order may be placed while halted");

        public Task<OrderResult> CancelAsync(string clientOrderId, CancellationToken ct) => throw new InvalidOperationException("nothing to cancel");

        public Task<OrderResult?> FindAsync(string clientOrderId, CancellationToken ct) => Task.FromResult<OrderResult?>(null);

        public Task<IReadOnlyList<Position>> GetOpenPositionsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Position>>([stray]);
    }
}
