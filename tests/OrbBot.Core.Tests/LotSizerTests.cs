using OrbBot.Core.Engines;

namespace OrbBot.Core.Tests;

/// <summary>Spec section 8 sizing, and spec test 35: lot sizing respects the maximum loss per trade. Worked example: delta 0.65 x R 60 x lot 75 = 2,925 per lot.</summary>
public sealed class LotSizerTests
{
    private static SizingResult Size(int lots = 5, decimal perTrade = 0, decimal perDay = 0, decimal cost = 0, decimal delta = 0.65m, decimal r = 60m, int lotSize = 75) =>
        LotSizer.Size(lots, perTrade, perDay, delta, r, lotSize, cost);

    [Fact]
    public void The_loss_per_lot_is_delta_times_R_times_lot_size()
    {
        Assert.Equal(2_925m, Size().LossPerLot);
    }

    [Fact]
    public void Test35_the_trade_is_cut_to_the_lots_the_loss_limit_affords()
    {
        SizingResult result = Size(lots: 5, perTrade: 10_000m);

        Assert.Equal(3, result.Lots);          // floor(10,000 / 2,925)
        Assert.Equal(10_000m, result.CapRupees);
    }

    [Fact]
    public void Test35_asking_for_fewer_lots_than_the_limit_affords_keeps_the_ask()
    {
        Assert.Equal(2, Size(lots: 2, perTrade: 10_000m).Lots);
    }

    [Fact]
    public void Test35_a_limit_below_the_loss_of_one_lot_gives_zero_lots_so_the_order_is_skipped()
    {
        Assert.Equal(0, Size(perTrade: 2_000m).Lots);
    }

    [Fact]
    public void A_limit_exactly_equal_to_the_loss_of_one_lot_affords_one_lot()
    {
        Assert.Equal(1, Size(perTrade: 2_925m).Lots);
    }

    [Fact]
    public void The_cost_buffer_counts_against_the_limit()
    {
        // 2,925 + 100 = 3,025 per lot; 9,000 / 3,025 = 2.97, so 2 lots, where without the buffer it would be 3.
        Assert.Equal(2, Size(perTrade: 9_000m, cost: 100m).Lots);
        Assert.Equal(3, Size(perTrade: 9_000m).Lots);
    }

    [Fact]
    public void Zero_means_no_limit_and_the_configured_lots_stand()
    {
        SizingResult result = Size(lots: 4);

        Assert.Equal(4, result.Lots);
        Assert.Null(result.CapRupees);
    }

    [Fact]
    public void The_tighter_of_the_trade_and_day_limits_applies()
    {
        Assert.Equal(1, Size(perTrade: 10_000m, perDay: 3_000m).Lots);
        Assert.Equal(3_000m, Size(perTrade: 10_000m, perDay: 3_000m).CapRupees);
        Assert.Equal(1, Size(perDay: 3_000m).Lots);
    }

    [Fact]
    public void The_sign_of_the_delta_does_not_matter_for_a_put()
    {
        Assert.Equal(Size(delta: 0.65m).LossPerLot, Size(delta: -0.65m).LossPerLot);
    }

    [Fact]
    public void A_wider_stop_costs_more_per_lot_and_so_buys_fewer_lots()
    {
        Assert.True(Size(perTrade: 10_000m, r: 120m).Lots < Size(perTrade: 10_000m, r: 60m).Lots);
    }

    [Theory]
    [InlineData(0, 0, 0, 60, 75, 0)]       // no lots asked
    [InlineData(1, -1, 0, 60, 75, 0)]      // negative limit
    [InlineData(1, 0, -1, 60, 75, 0)]      // negative day limit
    [InlineData(1, 0, 0, 0, 75, 0)]        // no risk distance
    [InlineData(1, 0, 0, 60, 0, 0)]        // no lot size
    [InlineData(1, 0, 0, 60, 75, -1)]      // negative cost
    public void Out_of_range_inputs_are_a_caller_error(int lots, double perTrade, double perDay, double r, int lotSize, double cost)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => LotSizer.Size(lots, (decimal)perTrade, (decimal)perDay, 0.65m, (decimal)r, lotSize, (decimal)cost));
    }
}
