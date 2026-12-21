using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Time;

namespace OrbBot.Adapters.Fyers.Tests;

/// <summary>Spec section 10, test 31: candle parsing keeps IST times and order. Plus the failures that must never pass silently.</summary>
public sealed class FyersHistoryParserTests
{
    private static readonly InstrumentRef Nifty = InstrumentRef.Spot(Underlying.Nifty);

    private static IReadOnlyList<Candle> Parse(string json) => FyersHistoryParser.Parse(json, Nifty, CandleInterval.FiveMinutes);

    [Fact]
    public void Test31_epoch_seconds_become_IST_times_in_the_order_received()
    {
        IReadOnlyList<Candle> candles = Parse(Fixtures.FiveMinuteOk);

        Assert.Equal(3, candles.Count);
        Assert.Equal(
            [Ist.At(new DateOnly(2026, 12, 22), new TimeOnly(9, 15)), Ist.At(new DateOnly(2026, 12, 22), new TimeOnly(9, 20)), Ist.At(new DateOnly(2026, 12, 22), new TimeOnly(9, 25))],
            candles.Select(c => c.Start));
        Assert.All(candles, c => Assert.Equal(Ist.Offset, c.Start.Offset));
        Assert.All(candles, c => Assert.Equal(Nifty, c.Instrument));
        Assert.All(candles, c => Assert.Equal(CandleInterval.FiveMinutes, c.Interval));
    }

    [Fact]
    public void Test31_prices_are_read_exactly()
    {
        Candle first = Parse(Fixtures.FiveMinuteOk)[0];

        Assert.Equal((25_800.5m, 25_803.85m, 25_798.35m, 25_801.6m), (first.Open, first.High, first.Low, first.Close));
    }

    [Fact]
    public void No_data_is_an_empty_list_not_an_error()
    {
        Assert.Empty(Parse(Fixtures.NoData));
    }

    [Theory]
    [InlineData(Fixtures.BadToken, MarketDataFailure.LoginRequired)]
    [InlineData(Fixtures.ExpiredToken, MarketDataFailure.LoginRequired)]
    [InlineData(Fixtures.RateLimited, MarketDataFailure.RateLimited)]
    [InlineData(Fixtures.InvalidSymbol, MarketDataFailure.InvalidRequest)]
    [InlineData("""{"s":"error","code":-999,"message":"boom"}""", MarketDataFailure.ProviderError)]
    public void An_error_response_maps_to_the_failure_kind_callers_act_on(string json, MarketDataFailure expected)
    {
        MarketDataException ex = Assert.Throws<MarketDataException>(() => Parse(json));

        Assert.Equal(expected, ex.Failure);
    }

    [Fact]
    public void Descending_candles_are_refused_not_reordered()
    {
        const string json = """{"s":"ok","candles":[[1797911400,1,2,1,1,0],[1797911100,1,2,1,1,0]]}""";

        MarketDataException ex = Assert.Throws<MarketDataException>(() => Parse(json));

        Assert.Equal(MarketDataFailure.DataCorrupt, ex.Failure);
        Assert.Contains("ascending", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Timestamps_outside_the_session_stop_the_load_because_the_epoch_assumption_may_be_wrong()
    {
        // 1797911100 + 19800 s is what an IST-shifted epoch would look like: 14:45 IST for what is really 09:15.
        const string shifted = """{"s":"ok","candles":[[1797930900,25800,25803,25798,25801,0],[1797931200,25801,25812,25800,25810,0]]}""";
        const string earlier = """{"s":"ok","candles":[[1797891300,25800,25803,25798,25801,0]]}""";

        Assert.Contains("outside the 09:15-15:30 session", Assert.Throws<MarketDataException>(() => Parse(shifted.Replace("1797930900", "1797946500"))).Message, StringComparison.Ordinal);
        Assert.Equal(MarketDataFailure.DataCorrupt, Assert.Throws<MarketDataException>(() => Parse(earlier)).Failure);
    }

    [Theory]
    [InlineData("""{"s":"ok","candles":[[1797911100,25900,25803,25798,25801,0]]}""")]            // open above high
    [InlineData("""{"s":"ok","candles":[[1797911100,1,2]]}""")]                                    // too few cells
    [InlineData("""{"s":"ok","candles":[["x",1,2,1,1,0]]}""")]                                      // time not a number
    [InlineData("""{"s":"ok","candles":[[1797911100,"1",2,1,1,0]]}""")]                              // price is a string
    [InlineData("""{"s":"ok","candles":[[1797911100,null,2,1,1,0]]}""")]                             // price is null
    [InlineData("""{"s":"ok"}""")]                                                                  // no candles array
    [InlineData("""{"s":"weird"}""")]                                                               // unknown status
    [InlineData("{}")]                                                                              // no status
    [InlineData("not json")]
    public void Malformed_or_inconsistent_responses_are_data_corruption(string json)
    {
        Assert.Equal(MarketDataFailure.DataCorrupt, Assert.Throws<MarketDataException>(() => Parse(json)).Failure);
    }
}
