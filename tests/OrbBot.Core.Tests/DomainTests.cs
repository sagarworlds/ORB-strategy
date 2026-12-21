using OrbBot.Core.Domain;
using OrbBot.Core.Engines;
using OrbBot.Core.Settings;
using OrbBot.Core.Time;

namespace OrbBot.Core.Tests;

/// <summary>Small domain rules: candles, instruments, signal levels and the risk limit boundary.</summary>
public sealed class DomainTests
{
    [Fact]
    public void A_candles_close_time_is_its_start_plus_its_length()
    {
        Assert.Equal(Fx.At("09:35"), Fx.Five("09:30", 25_890m).CloseTime);
        Assert.Equal(Fx.At("09:30"), Fx.RangeCandle(25_880m, 25_800m).CloseTime);
        Assert.Equal(Fx.At("10:01"), Fx.One("10:00", 1m, 1m, 1m, 1m).CloseTime);
    }

    [Fact]
    public void Times_are_compared_in_IST_even_when_a_provider_sends_UTC()
    {
        DateTimeOffset utc = Fx.At("09:30").ToUniversalTime();

        Assert.Equal(new TimeOnly(9, 30), Ist.TimeOf(utc));
        Assert.Equal(Fx.Day, Ist.DateOf(utc));
        Assert.Equal(Ist.Offset, Ist.ToIst(utc).Offset);
    }

    [Theory]
    [InlineData(25_890, 25_880, 25_870, 25_890, "open")]       // open above high
    [InlineData(25_870, 25_880, 25_870, 25_890, "close")]      // close above high
    [InlineData(25_870, 25_860, 25_880, 25_870, "low is above high")]
    [InlineData(0, 25_880, 25_870, 25_875, "positive")]
    public void Inconsistent_candles_are_reported(int open, int high, int low, int close, string fragment)
    {
        var candle = new Candle(Fx.Spot(), CandleInterval.FiveMinutes, Fx.At("09:30"), open, high, low, close);

        Assert.Contains(fragment, CandleValidator.FindProblem(candle), StringComparison.Ordinal);
    }

    [Fact]
    public void A_candle_off_its_boundary_is_reported()
    {
        var candle = new Candle(Fx.Spot(), CandleInterval.FiveMinutes, Fx.At("09:32"), 1m, 1m, 1m, 1m);

        Assert.Contains("boundary", CandleValidator.FindProblem(candle), StringComparison.Ordinal);
    }

    [Fact]
    public void A_consistent_candle_has_no_problem()
    {
        Assert.Null(CandleValidator.FindProblem(Fx.Five("09:30", 25_890m, high: 25_900m, low: 25_880m)));
    }

    [Fact]
    public void The_range_midpoint_is_exact()
    {
        var range = new OpeningRange(25_880.25m, 25_800.50m);

        Assert.Equal(25_840.375m, range.Mid);
        Assert.Equal(79.75m, range.Width);
    }

    [Fact]
    public void Signal_levels_follow_the_direction_and_the_configured_multiples()
    {
        Signal up = Signal.Create(Underlying.Nifty, Direction.Upside, Fx.At("09:40"), 25_900m, [], Fx.Worked, [1m, 1.5m, 2m]);

        Assert.Equal([25_960m, 25_990m, 26_020m], up.Levels.Targets);
        Assert.Equal(1.5m, up.ResultInR(25_990m));
        Assert.Equal(-1m, up.ResultInR(25_840m));
    }

    [Fact]
    public void A_signal_with_no_risk_cannot_be_built()
    {
        Assert.Throws<ArgumentException>(() =>
            Signal.Create(Underlying.Nifty, Direction.Upside, Fx.At("09:40"), 25_840m, [], Fx.Worked, Fx.Multiples));
    }

    [Fact]
    public void Signals_with_the_same_content_are_equal()
    {
        Assert.Equal(Fx.UpSignal(), Fx.UpSignal());
        Assert.Equal(Fx.UpSignal().GetHashCode(), Fx.UpSignal().GetHashCode());
        Assert.NotEqual(Fx.UpSignal(), Fx.DownSignal());
    }

    [Fact]
    public void Risk_exactly_at_the_limit_is_accepted_and_one_tick_over_is_skipped()
    {
        // Entry 25,900, limit 0.4% = 103.60. M = (25,880 + L) / 2, so L 25,712.80 gives R exactly 103.60 and L 25,712.70 gives 103.65.
        var settings = new OrbSettings();
        var filter = new RiskFilter();
        decimal entry = 25_900m;

        Signal atLimit = Signal.Create(Underlying.Nifty, Direction.Upside, Fx.At("09:40"), entry, [], new OpeningRange(25_880m, 25_712.8m), Fx.Multiples);
        Signal over = Signal.Create(Underlying.Nifty, Direction.Upside, Fx.At("09:40"), entry, [], new OpeningRange(25_880m, 25_712.7m), Fx.Multiples);

        Assert.Equal(103.60m, atLimit.R);
        Assert.True(filter.Evaluate(atLimit, settings).IsAccepted);
        Assert.False(filter.Evaluate(over, settings).IsAccepted);
    }

    [Fact]
    public void The_worked_example_is_comfortably_inside_the_limit()
    {
        RiskDecision decision = new RiskFilter().Evaluate(Fx.UpSignal(), new OrbSettings());

        Assert.True(decision.IsAccepted);
        Assert.Equal(60m, decision.Risk);
        Assert.Equal(103.6m, decision.Limit);
    }

    [Fact]
    public void An_instrument_must_fit_its_kind()
    {
        Assert.Throws<ArgumentException>(() => new InstrumentRef(Underlying.Nifty, InstrumentKind.Index, strike: 25_000m));
        Assert.Throws<ArgumentException>(() => new InstrumentRef(Underlying.Nifty, InstrumentKind.Option, new DateOnly(2026, 12, 29)));
        Assert.Throws<ArgumentException>(() => new InstrumentRef(Underlying.Nifty, InstrumentKind.Future));
        Assert.Equal(25_850m, InstrumentRef.Option(Underlying.Nifty, new DateOnly(2026, 12, 29), 25_850m, OptionRight.Call).Strike);
    }
}
