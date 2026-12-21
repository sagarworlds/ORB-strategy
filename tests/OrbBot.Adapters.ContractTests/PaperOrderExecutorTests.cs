using Microsoft.Extensions.Logging.Abstractions;
using OrbBot.Adapters.ContractTests.Fakes;
using OrbBot.Adapters.Paper;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;

namespace OrbBot.Adapters.ContractTests;

/// <summary>The paper executor against the shared executor contract (no slippage), then what is specific to it.</summary>
public sealed class PaperOrderExecutorContractTests : OrderExecutorContract
{
    protected override IOrderExecutor Create(JumpingClock clock, PriceBoard board) =>
        new PaperOrderExecutor(board, new PaperOptions { SlippagePercent = 0m }, clock, NullLogger<PaperOrderExecutor>.Instance);
}

/// <summary>Slippage, tick rounding, restart restoration and option validation of the paper executor.</summary>
public sealed class PaperOrderExecutorTests
{
    private static readonly InstrumentRef Instrument = InstrumentRef.Option(Underlying.Nifty, new DateOnly(2026, 12, 29), 25_850m, OptionRight.Call);

    private static (PaperOrderExecutor Executor, JumpingClock Clock) Create(decimal slippage, decimal price = 182.50m)
    {
        var clock = new JumpingClock(new DateTimeOffset(2026, 12, 22, 4, 10, 0, TimeSpan.Zero));
        var executor = new PaperOrderExecutor(new PriceBoard(clock, _ => price), new PaperOptions { SlippagePercent = slippage }, clock, NullLogger<PaperOrderExecutor>.Instance);
        return (executor, clock);
    }

    private static OrderRequest Order(string id, OrderSide side, decimal tick = 0.05m, int lots = 1) =>
        new(new Contract(Instrument, 75, tick), side, lots, OrderType.Market, null, ProductType.Intraday, id, TimeSpan.FromSeconds(20));

    [Fact]
    public async Task A_buy_fills_above_the_last_price_by_the_slippage_and_a_sell_below_it()
    {
        (PaperOrderExecutor executor, _) = Create(slippage: 1m, price: 200m);

        OrderResult buy = await executor.PlaceAsync(Order("B", OrderSide.Buy), CancellationToken.None);
        OrderResult sell = await executor.PlaceAsync(Order("S", OrderSide.Sell), CancellationToken.None);

        Assert.Equal(202m, buy.FillPrice);   // 200 x 1.01
        Assert.Equal(198m, sell.FillPrice);  // 200 x 0.99
    }

    [Fact]
    public async Task Prices_round_against_the_trader_to_the_tick_size()
    {
        (PaperOrderExecutor executor, _) = Create(slippage: 0.5m, price: 182.50m);

        OrderResult buy = await executor.PlaceAsync(Order("B", OrderSide.Buy), CancellationToken.None);
        OrderResult sell = await executor.PlaceAsync(Order("S", OrderSide.Sell), CancellationToken.None);

        Assert.Equal(183.45m, buy.FillPrice);    // 183.4125 rounded up to the next 0.05
        Assert.Equal(181.55m, sell.FillPrice);   // 181.5875 rounded down to 0.05
    }

    [Fact]
    public async Task Without_a_known_tick_size_prices_round_to_the_paisa_against_the_trader()
    {
        (PaperOrderExecutor executor, _) = Create(slippage: 0.5m, price: 182.50m);

        OrderResult buy = await executor.PlaceAsync(Order("B", OrderSide.Buy, tick: 0m), CancellationToken.None);
        OrderResult sell = await executor.PlaceAsync(Order("S", OrderSide.Sell, tick: 0m), CancellationToken.None);

        Assert.Equal(183.42m, buy.FillPrice);   // 183.4125 up
        Assert.Equal(181.58m, sell.FillPrice);  // 181.5875 down
    }

    [Fact]
    public async Task A_limit_the_slippage_makes_unreachable_is_cancelled_so_slippage_is_not_free_to_ignore()
    {
        (PaperOrderExecutor executor, JumpingClock clock) = Create(slippage: 0.5m, price: 182.50m);
        var request = new OrderRequest(new Contract(Instrument, 75, 0.05m), OrderSide.Buy, 1, OrderType.Limit, 182.60m, ProductType.Intraday, "B", TimeSpan.FromSeconds(20));

        Task<OrderResult> placing = executor.PlaceAsync(request, CancellationToken.None);
        await clock.RunAsync(placing);

        Assert.Equal(OrderStatus.Unfilled, (await placing).Status);   // the simulated fill, 183.45, is above the 182.60 limit
    }

    [Fact]
    public async Task A_restored_executor_holds_the_positions_and_returns_original_outcomes_for_ids_already_used()
    {
        (PaperOrderExecutor executor, _) = Create(slippage: 0m);
        var contract = new Contract(Instrument, 75, 0.05m);
        var original = new OrderResult("ORB-1-BUY", "PAPER-ORB-1-BUY", OrderStatus.Filled, 183.40m, 2, "Filled");
        executor.Restore([new Position(contract, 2, 183.40m)], [original]);

        Position held = Assert.Single(await executor.GetOpenPositionsAsync(CancellationToken.None));
        OrderResult again = await executor.PlaceAsync(Order("ORB-1-BUY", OrderSide.Buy, lots: 2), CancellationToken.None);
        OrderResult close = await executor.PlaceAsync(Order("ORB-1-SELL", OrderSide.Sell, lots: 2), CancellationToken.None);

        Assert.Equal((2, 183.40m), (held.Lots, held.AveragePrice));
        Assert.True(again.IsDuplicate);
        Assert.Equal(183.40m, again.FillPrice);
        Assert.Equal(OrderStatus.Filled, close.Status);
        Assert.Empty(await executor.GetOpenPositionsAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Restoring_replaces_whatever_was_held()
    {
        (PaperOrderExecutor executor, _) = Create(slippage: 0m);
        await executor.PlaceAsync(Order("B", OrderSide.Buy), CancellationToken.None);

        executor.Restore([], []);

        Assert.Empty(await executor.GetOpenPositionsAsync(CancellationToken.None));
        Assert.False((await executor.PlaceAsync(Order("B", OrderSide.Buy), CancellationToken.None)).IsDuplicate);
    }

    [Fact]
    public async Task The_broker_id_is_derived_from_the_client_id_so_it_survives_a_restart()
    {
        (PaperOrderExecutor executor, _) = Create(slippage: 0m);

        OrderResult result = await executor.PlaceAsync(Order("ORB-20261222-NIFTY-0940-BUY", OrderSide.Buy), CancellationToken.None);

        Assert.Equal("PAPER-ORB-20261222-NIFTY-0940-BUY", result.BrokerOrderId);
    }

    [Theory]
    [InlineData(-0.1, false)]
    [InlineData(0, true)]
    [InlineData(0.5, true)]
    [InlineData(100, false)]
    public void Slippage_must_be_from_zero_up_to_a_hundred(double slippage, bool valid)
    {
        Assert.Equal(valid, new PaperOptions { SlippagePercent = (decimal)slippage }.Validate().Count == 0);
    }

    [Fact]
    public void The_default_slippage_is_pessimistic_not_zero()
    {
        Assert.Equal(0.5m, new PaperOptions().SlippagePercent);
    }
}
