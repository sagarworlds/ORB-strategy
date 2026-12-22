using OrbBot.Adapters.ContractTests.Fakes;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;

namespace OrbBot.Adapters.ContractTests;

/// <summary>
/// The suite every <see cref="IOrderExecutor"/> must pass (spec section 4.6), including spec test 36: a duplicate client order id
/// never produces a second order. Derive from it and supply an executor that fills at <paramref name="price"/> with no slippage.
/// </summary>
public abstract class OrderExecutorContract
{
    /// <summary>NIFTY 25850 CE, lot size 75, tick 0.05.</summary>
    protected static readonly Contract Option = new(
        InstrumentRef.Option(Underlying.Nifty, new DateOnly(2026, 12, 29), 25_850m, OptionRight.Call), 75, 0.05m);

    /// <summary>Creates the executor under test. Fills must happen exactly at the price the board shows (no slippage).</summary>
    /// <param name="clock">The clock.</param>
    /// <param name="board">The price source.</param>
    /// <returns>The executor.</returns>
    protected abstract IOrderExecutor Create(JumpingClock clock, PriceBoard board);

    private (IOrderExecutor Executor, JumpingClock Clock, PriceBoard Board) Setup(Func<DateTimeOffset, decimal>? price = null)
    {
        var clock = new JumpingClock(new DateTimeOffset(2026, 12, 22, 4, 10, 0, TimeSpan.Zero));
        var board = new PriceBoard(clock, price ?? (_ => 182.50m));
        return (Create(clock, board), clock, board);
    }

    private static OrderRequest Order(string id, OrderSide side = OrderSide.Buy, int lots = 1, OrderType type = OrderType.Market, decimal? limit = null, int timeoutSeconds = 20) =>
        new(Option, side, lots, type, limit, ProductType.Intraday, id, TimeSpan.FromSeconds(timeoutSeconds));

    private static async Task<OrderResult> Place(IOrderExecutor executor, JumpingClock clock, OrderRequest request)
    {
        Task<OrderResult> task = executor.PlaceAsync(request, CancellationToken.None);
        await clock.RunAsync(task);
        return await task;
    }

    [Fact]
    public async Task A_market_buy_fills_at_the_price_and_opens_a_position()
    {
        (IOrderExecutor executor, JumpingClock clock, _) = Setup();

        OrderResult result = await Place(executor, clock, Order("A-1", lots: 2));

        Assert.Equal((OrderStatus.Filled, 182.50m, 2, false), (result.Status, result.FillPrice, result.FilledLots, result.IsDuplicate));
        Position position = Assert.Single(await executor.GetOpenPositionsAsync(CancellationToken.None));
        Assert.Equal((2, 182.50m, Option.Instrument), (position.Lots, position.AveragePrice, position.Contract.Instrument));
        Assert.Equal("A-1", result.ClientOrderId);
        Assert.False(string.IsNullOrWhiteSpace(result.BrokerOrderId));
    }

    [Fact]
    public async Task A_marketable_limit_buy_fills()
    {
        (IOrderExecutor executor, JumpingClock clock, _) = Setup();

        OrderResult result = await Place(executor, clock, Order("A-1", type: OrderType.Limit, limit: 183.41m));

        Assert.Equal(OrderStatus.Filled, result.Status);
        Assert.Equal(182.50m, result.FillPrice);   // filled at the market, which was better than the limit
    }

    [Fact]
    public async Task A_limit_buy_that_never_becomes_marketable_is_cancelled_after_its_timeout_and_holds_nothing()
    {
        (IOrderExecutor executor, JumpingClock clock, _) = Setup();
        DateTimeOffset start = clock.GetUtcNow();

        OrderResult result = await Place(executor, clock, Order("A-1", type: OrderType.Limit, limit: 150m, timeoutSeconds: 20));

        Assert.Equal(OrderStatus.Unfilled, result.Status);
        Assert.Null(result.FillPrice);
        Assert.InRange((clock.GetUtcNow() - start).TotalSeconds, 20, 21);
        Assert.Empty(await executor.GetOpenPositionsAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_limit_buy_fills_if_the_price_comes_down_to_it_before_the_timeout()
    {
        DateTimeOffset origin = new(2026, 12, 22, 4, 10, 0, TimeSpan.Zero);
        (IOrderExecutor executor, JumpingClock clock, _) = Setup(t => t < origin.AddSeconds(8) ? 190m : 182.50m);

        OrderResult result = await Place(executor, clock, Order("A-1", type: OrderType.Limit, limit: 183.41m));

        Assert.Equal((OrderStatus.Filled, 182.50m), (result.Status, result.FillPrice));
    }

    [Fact]
    public async Task A_sell_closes_the_position_and_a_partial_sell_leaves_the_rest()
    {
        (IOrderExecutor executor, JumpingClock clock, _) = Setup();
        await Place(executor, clock, Order("B-1", lots: 3));

        OrderResult partial = await Place(executor, clock, Order("S-1", OrderSide.Sell, lots: 1));
        Assert.Equal(OrderStatus.Filled, partial.Status);
        Assert.Equal(2, Assert.Single(await executor.GetOpenPositionsAsync(CancellationToken.None)).Lots);

        await Place(executor, clock, Order("S-2", OrderSide.Sell, lots: 2));
        Assert.Empty(await executor.GetOpenPositionsAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Selling_what_is_not_held_is_refused()
    {
        (IOrderExecutor executor, JumpingClock clock, _) = Setup();

        OrderResult none = await Place(executor, clock, Order("S-1", OrderSide.Sell));
        await Place(executor, clock, Order("B-1"));
        OrderResult tooMany = await Place(executor, clock, Order("S-2", OrderSide.Sell, lots: 2));

        Assert.Equal(OrderStatus.Rejected, none.Status);
        Assert.Equal(OrderStatus.Rejected, tooMany.Status);
        Assert.Equal(1, Assert.Single(await executor.GetOpenPositionsAsync(CancellationToken.None)).Lots);
    }

    [Fact]
    public async Task Test36_a_duplicate_client_order_id_never_places_a_second_order_and_returns_the_original_outcome()
    {
        (IOrderExecutor executor, JumpingClock clock, _) = Setup();
        OrderResult first = await Place(executor, clock, Order("ORB-20261222-NIFTY-0940-BUY", lots: 2));

        OrderResult again = await Place(executor, clock, Order("ORB-20261222-NIFTY-0940-BUY", lots: 2));

        Assert.True(again.IsDuplicate);
        Assert.Equal((first.BrokerOrderId, first.Status, first.FillPrice, first.FilledLots), (again.BrokerOrderId, again.Status, again.FillPrice, again.FilledLots));
        Assert.Equal(2, Assert.Single(await executor.GetOpenPositionsAsync(CancellationToken.None)).Lots);   // not 4
    }

    [Fact]
    public async Task Test36_even_a_refused_or_unfilled_order_is_not_sent_again_under_the_same_id()
    {
        DateTimeOffset origin = new(2026, 12, 22, 4, 10, 0, TimeSpan.Zero);
        (IOrderExecutor executor, JumpingClock clock, _) = Setup(t => t < origin.AddSeconds(60) ? 190m : 100m);
        OrderResult unfilled = await Place(executor, clock, Order("A-1", type: OrderType.Limit, limit: 150m));
        Assert.Equal(OrderStatus.Unfilled, unfilled.Status);

        // The price is now low enough to fill, but the id was used: the original outcome stands.
        await clock.RunUntilAsync(Task.Delay(TimeSpan.FromSeconds(120), clock), origin.AddSeconds(120));
        OrderResult again = await Place(executor, clock, Order("A-1", type: OrderType.Limit, limit: 150m));

        Assert.True(again.IsDuplicate);
        Assert.Equal(OrderStatus.Unfilled, again.Status);
        Assert.Empty(await executor.GetOpenPositionsAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Different_ids_are_different_orders()
    {
        (IOrderExecutor executor, JumpingClock clock, _) = Setup();

        await Place(executor, clock, Order("A-1"));
        await Place(executor, clock, Order("A-2"));

        Assert.Equal(2, Assert.Single(await executor.GetOpenPositionsAsync(CancellationToken.None)).Lots);
    }

    [Fact]
    public async Task Two_buys_average_their_prices_by_lots()
    {
        DateTimeOffset origin = new(2026, 12, 22, 4, 10, 0, TimeSpan.Zero);
        (IOrderExecutor executor, JumpingClock clock, _) = Setup(t => t < origin.AddMinutes(1) ? 100m : 130m);
        await Place(executor, clock, Order("A-1", lots: 1));
        await clock.RunUntilAsync(Task.Delay(TimeSpan.FromMinutes(2), clock), origin.AddMinutes(2));
        await Place(executor, clock, Order("A-2", lots: 2));

        Position position = Assert.Single(await executor.GetOpenPositionsAsync(CancellationToken.None));

        Assert.Equal((3, 120m), (position.Lots, position.AveragePrice));   // (100 + 130 x 2) / 3 = 120
    }

    [Fact]
    public async Task With_no_price_a_market_order_is_refused_and_does_not_throw()
    {
        (IOrderExecutor executor, JumpingClock clock, PriceBoard board) = Setup();
        board.Down = true;

        OrderResult result = await Place(executor, clock, Order("A-1"));

        Assert.Equal(OrderStatus.Rejected, result.Status);
        Assert.Empty(await executor.GetOpenPositionsAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData("", 1, false)]
    [InlineData("A-1", 0, false)]
    [InlineData("A-1", 1, true)]
    public async Task A_malformed_order_is_refused_not_thrown(string id, int lots, bool limitWithoutPrice)
    {
        (IOrderExecutor executor, JumpingClock clock, _) = Setup();
        OrderRequest request = limitWithoutPrice ? Order(id, type: OrderType.Limit, limit: null) : Order(id, lots: lots);

        OrderResult result = await Place(executor, clock, request);

        Assert.Equal(OrderStatus.Rejected, result.Status);
        Assert.Empty(await executor.GetOpenPositionsAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Cancelling_a_filled_or_unknown_order_is_reported_not_an_error()
    {
        (IOrderExecutor executor, JumpingClock clock, _) = Setup();
        OrderResult filled = await Place(executor, clock, Order("A-1"));

        OrderResult cancelFilled = await executor.CancelAsync(filled.BrokerOrderId, CancellationToken.None);
        OrderResult cancelUnknown = await executor.CancelAsync("nope", CancellationToken.None);

        Assert.Contains("already", cancelFilled.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(OrderStatus.Rejected, cancelUnknown.Status);
        Assert.Single(await executor.GetOpenPositionsAsync(CancellationToken.None));   // the position is untouched
    }

    [Fact]
    public async Task An_order_can_be_found_by_the_bots_id_and_an_id_never_sent_is_not_found()
    {
        (IOrderExecutor executor, JumpingClock clock, _) = Setup();
        OrderResult placed = await Place(executor, clock, Order("A-1", lots: 2));

        OrderResult? found = await executor.FindAsync("A-1", CancellationToken.None);
        OrderResult? never = await executor.FindAsync("A-2", CancellationToken.None);

        Assert.NotNull(found);
        Assert.Equal((placed.BrokerOrderId, OrderStatus.Filled, 2), (found.BrokerOrderId, found.Status, found.FilledLots));
        Assert.Null(never);
    }
}
