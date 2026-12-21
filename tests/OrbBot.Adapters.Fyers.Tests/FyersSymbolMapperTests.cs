using OrbBot.Core.Domain;

namespace OrbBot.Adapters.Fyers.Tests;

/// <summary>Spec section 10, test 30: canonical to broker symbol mapping round-trips.</summary>
public sealed class FyersSymbolMapperTests
{
    [Theory]
    [InlineData("NIFTY", Exchange.Nse, "NSE:NIFTY50-INDEX")]
    [InlineData("BANKNIFTY", Exchange.Nse, "NSE:NIFTYBANK-INDEX")]
    [InlineData("SENSEX", Exchange.Bse, "BSE:SENSEX-INDEX")]
    public void Test30_a_canonical_index_maps_to_its_Fyers_symbol_and_back(string code, Exchange exchange, string symbol)
    {
        var instrument = InstrumentRef.Spot(new Underlying(code, exchange, InstrumentKind.Index));

        Assert.True(FyersSymbolMapper.TryToFyers(instrument, out string mapped));
        Assert.Equal(symbol, mapped);
        Assert.True(FyersSymbolMapper.TryFromFyers(mapped, out InstrumentRef? back));
        Assert.Equal(instrument, back);
    }

    [Fact]
    public void Test30_the_reverse_mapping_ignores_case()
    {
        Assert.True(FyersSymbolMapper.TryFromFyers("nse:nifty50-index", out InstrumentRef? instrument));
        Assert.Equal(Underlying.Nifty, instrument!.Underlying);
    }

    [Fact]
    public void Test30_an_underlying_on_the_wrong_exchange_does_not_map()
    {
        var sensexOnNse = InstrumentRef.Spot(new Underlying("SENSEX", Exchange.Nse, InstrumentKind.Index));

        Assert.False(FyersSymbolMapper.TryToFyers(sensexOnNse, out _));
    }

    [Fact]
    public void Test30_options_and_unknown_indices_are_not_mapped_by_this_adapter_yet()
    {
        var option = InstrumentRef.Option(Underlying.Nifty, new DateOnly(2026, 12, 29), 25_850m, OptionRight.Call);
        var unknown = InstrumentRef.Spot(new Underlying("MIDCPNIFTY", Exchange.Nse, InstrumentKind.Index));

        Assert.False(FyersSymbolMapper.TryToFyers(option, out _));
        Assert.False(FyersSymbolMapper.TryToFyers(unknown, out _));
        Assert.False(FyersSymbolMapper.TryFromFyers("NSE:RELIANCE-EQ", out _));
    }

    [Theory]
    [InlineData(CandleInterval.OneMinute, "1")]
    [InlineData(CandleInterval.FiveMinutes, "5")]
    [InlineData(CandleInterval.FifteenMinutes, "15")]
    public void Intervals_map_to_minute_resolutions(CandleInterval interval, string resolution)
    {
        Assert.Equal(resolution, FyersSymbolMapper.Resolution(interval));
    }
}
