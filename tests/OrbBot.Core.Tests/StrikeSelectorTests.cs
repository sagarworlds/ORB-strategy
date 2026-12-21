using OrbBot.Core.Domain;
using OrbBot.Core.Engines;

namespace OrbBot.Core.Tests;

/// <summary>Spec section 10, tests 23-24.</summary>
public sealed class StrikeSelectorTests
{
    private static readonly decimal[] EveryFifty = [25_700m, 25_750m, 25_800m, 25_850m, 25_900m, 25_950m, 26_000m];

    private static decimal Selected(StrikeSelection selection) => Assert.IsType<StrikeSelected>(selection).Strike;

    [Fact]
    public void Test23_CE_with_the_index_at_25900_picks_25850()
    {
        Assert.Equal(25_850m, Selected(StrikeSelector.Select(Direction.Upside, 25_900m, EveryFifty, 1)));
    }

    [Fact]
    public void Test23_CE_with_the_index_at_25860_picks_25850()
    {
        Assert.Equal(25_850m, Selected(StrikeSelector.Select(Direction.Upside, 25_860m, EveryFifty, 1)));
    }

    [Fact]
    public void Test23_PE_with_the_index_at_25900_picks_25950()
    {
        Assert.Equal(25_950m, Selected(StrikeSelector.Select(Direction.Downside, 25_900m, EveryFifty, 1)));
    }

    [Fact]
    public void Test23_a_strike_equal_to_the_index_is_at_the_money_so_it_is_skipped()
    {
        Assert.Equal(25_850m, Selected(StrikeSelector.Select(Direction.Upside, 25_900m, EveryFifty, 1)));
        Assert.Equal(25_950m, Selected(StrikeSelector.Select(Direction.Downside, 25_900m, EveryFifty, 1)));
    }

    [Fact]
    public void Test23_deeper_ITM_steps_one_listed_strike_further_per_level()
    {
        Assert.Equal(25_800m, Selected(StrikeSelector.Select(Direction.Upside, 25_900m, EveryFifty, 2)));
        Assert.Equal(26_000m, Selected(StrikeSelector.Select(Direction.Downside, 25_900m, EveryFifty, 2)));
    }

    [Fact]
    public void Test24_uneven_strikes_from_the_catalog_are_followed_not_assumed()
    {
        decimal[] uneven = [25_500m, 25_600m, 25_650m, 25_900m, 26_000m, 26_300m];

        Assert.Equal(25_650m, Selected(StrikeSelector.Select(Direction.Upside, 25_900m, uneven, 1)));
        Assert.Equal(25_600m, Selected(StrikeSelector.Select(Direction.Upside, 25_900m, uneven, 2)));
        Assert.Equal(26_000m, Selected(StrikeSelector.Select(Direction.Downside, 25_900m, uneven, 1)));
        Assert.Equal(26_300m, Selected(StrikeSelector.Select(Direction.Downside, 25_900m, uneven, 2)));
    }

    [Fact]
    public void Test24_unsorted_input_with_duplicates_gives_the_same_answer()
    {
        decimal[] shuffled = [26_000m, 25_850m, 25_700m, 25_850m, 25_950m, 25_800m, 25_900m, 25_750m];

        Assert.Equal(25_850m, Selected(StrikeSelector.Select(Direction.Upside, 25_900m, shuffled, 1)));
        Assert.Equal(25_800m, Selected(StrikeSelector.Select(Direction.Upside, 25_900m, shuffled, 2)));
    }

    [Fact]
    public void Too_few_listed_strikes_is_a_result_not_an_exception()
    {
        StrikeUnavailable unavailable = Assert.IsType<StrikeUnavailable>(StrikeSelector.Select(Direction.Upside, 25_900m, [25_950m, 26_000m], 1));

        Assert.Contains("ITM-1", unavailable.Reason, StringComparison.Ordinal);
        Assert.IsType<StrikeUnavailable>(StrikeSelector.Select(Direction.Downside, 25_900m, [25_500m], 1));
    }

    [Fact]
    public void An_ITM_depth_below_one_is_a_caller_error()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => StrikeSelector.Select(Direction.Upside, 25_900m, EveryFifty, 0));
    }
}
