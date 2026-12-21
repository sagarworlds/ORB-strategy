using OrbBot.Application.Live;
using OrbBot.Core.Domain;
using OrbBot.Core.Settings;
using OrbBot.Core.Time;

namespace OrbBot.Application.Tests.Live;

/// <summary>Number formatting and message templates from spec section 7.1.</summary>
public sealed class ComposerTests
{
    [Theory]
    [InlineData(0, 0, "0")]
    [InlineData(999, 0, "999")]
    [InlineData(1000, 0, "1,000")]
    [InlineData(25880, 0, "25,880")]
    [InlineData(100000, 0, "1,00,000")]
    [InlineData(125880, 0, "1,25,880")]
    [InlineData(12345678, 0, "1,23,45,678")]
    [InlineData(182.5, 2, "182.50")]
    [InlineData(125880.5, 2, "1,25,880.50")]
    [InlineData(-1234, 0, "-1,234")]
    [InlineData(0.5, 0, "1")]
    public void Indian_grouping_puts_three_digits_then_pairs(double value, int decimals, string expected)
    {
        Assert.Equal(expected, IndianNumber.Format((decimal)value, decimals));
    }

    [Theory]
    [InlineData(25840, "25,840")]
    [InlineData(25840.5, "25,840.5")]
    [InlineData(25840.375, "25,840.38")]
    [InlineData(25840.00, "25,840")]
    public void Index_levels_show_decimals_only_when_there_are_some(double level, string expected)
    {
        Assert.Equal(expected, IndianNumber.Level((decimal)level));
    }

    [Theory]
    [InlineData(1, "+1.0R")]
    [InlineData(0.2, "+0.2R")]
    [InlineData(0, "0.0R")]
    [InlineData(-1, "−1.0R")]
    [InlineData(0.04, "0.0R")]
    [InlineData(-0.04, "0.0R")]
    [InlineData(2.55, "+2.6R")]
    public void Results_in_R_use_a_true_minus_sign_and_one_decimal(double r, string expected)
    {
        Assert.Equal(expected, AlertComposer.R((decimal)r));
    }

    [Fact]
    public void A_downside_signal_reads_as_a_put_below_L()
    {
        Signal signal = Signal.Create(Underlying.Nifty, Direction.Downside, Ist.At(LiveDay.Date, new TimeOnly(9, 40)), 25_780m, [TriggerReason.FiveMinuteConfirmation], new OpeningRange(25_880m, 25_800m), [1m, 2m, 3m]);

        string text = AlertComposer.Signal(signal, new OrbSettings(), new OptionPlan(null, null, null, "no catalog"));

        Assert.StartsWith("NIFTY · BUY PE · downside break\nConfirmed 09:40 (2 × 5-min closes below L)\nEntry 25,780 · R 60\nSL 25,840 · T1 25,720 · T2 25,660 · T3 25,600", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Both_paths_are_named_when_both_completed_the_signal()
    {
        Signal signal = Signal.Create(Underlying.Nifty, Direction.Upside, Ist.At(LiveDay.Date, new TimeOnly(9, 45)), 25_900m, [TriggerReason.FiveMinuteConfirmation, TriggerReason.FifteenMinuteClose], new OpeningRange(25_880m, 25_800m), [1m, 2m, 3m]);

        string text = AlertComposer.Signal(signal, new OrbSettings(), new OptionPlan(null, null, null, "x"));

        Assert.Contains("Confirmed 09:45 (2 × 5-min closes above H and 15-min close above H)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_fractional_midpoint_is_shown_to_two_places()
    {
        string text = AlertComposer.Range(Underlying.Nifty, new OpeningRange(25_880.25m, 25_800.50m), new OrbSettings());

        Assert.StartsWith("NIFTY range 09:15–09:30: H 25,880.25 · L 25,800.5 · M 25,840.38 (79.75 pts)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_stale_feed_warning_matches_the_template()
    {
        Assert.Equal("Price feed stale for 30 s during an open trade · watch it manually", AlertComposer.StaleFeed(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void The_month_line_uses_the_singular_for_one_trade()
    {
        string text = AlertComposer.Summary(LiveDay.Date, null, false, new MonthSummary(1, 0, 1, -1m));

        Assert.EndsWith("Month so far: 1 trade · 0 W / 1 L · −1.0R", text, StringComparison.Ordinal);
    }
}
