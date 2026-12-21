using OrbBot.Adapters.ContractTests.Fakes;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Time;

namespace OrbBot.Adapters.ContractTests;

/// <summary>
/// The suite every <see cref="ICandleSource"/> adapter must pass (spec section 4.6, test 31). Derive from it and supply a
/// source that serves the seed candles; no live broker is ever called.
/// </summary>
public abstract class CandleSourceContract
{
    private static readonly InstrumentRef Nifty = InstrumentRef.Spot(Underlying.Nifty);
    private static readonly DateOnly Nov30 = new(2026, 11, 30);
    private static readonly DateOnly Dec01 = new(2026, 12, 1);
    private static readonly DateOnly Dec22 = new(2026, 12, 22);

    /// <summary>Gets the seed: NIFTY 5-minute candles over three days spanning a month end, NIFTY 15-minute candles and SENSEX candles.</summary>
    protected static IReadOnlyList<Candle> Seed { get; } =
    [
        .. CandleFactory.Series(Underlying.Nifty, CandleInterval.FiveMinutes, Nov30, "09:15", 3, 25_000m),
        .. CandleFactory.Series(Underlying.Nifty, CandleInterval.FiveMinutes, Dec01, "09:15", 3, 25_100m),
        .. CandleFactory.Series(Underlying.Nifty, CandleInterval.FiveMinutes, Dec22, "09:15", 9, 25_800m),
        .. CandleFactory.Series(Underlying.Nifty, CandleInterval.FifteenMinutes, Dec22, "09:15", 2, 25_800m),
        .. CandleFactory.Series(Underlying.Sensex, CandleInterval.FiveMinutes, Dec22, "09:15", 2, 84_000m),
    ];

    /// <summary>Creates the source under test, serving exactly the given candles.</summary>
    /// <param name="seed">The candles the source must serve.</param>
    /// <returns>The source.</returns>
    protected abstract ICandleSource CreateSource(IReadOnlyList<Candle> seed);

    private Task<IReadOnlyList<Candle>> Get(InstrumentRef instrument, CandleInterval interval, DateOnly from, DateOnly toExclusive) =>
        CreateSource(Seed).GetCandlesAsync(instrument, interval, Ist.At(from, TimeOnly.MinValue), Ist.At(toExclusive, TimeOnly.MinValue), CancellationToken.None);

    [Fact]
    public async Task Returns_exactly_the_candles_of_the_window_in_ascending_order()
    {
        IReadOnlyList<Candle> result = await Get(Nifty, CandleInterval.FiveMinutes, Dec22, Dec22.AddDays(1));

        Candle[] expected = Seed.Where(c => c.Instrument == Nifty && c.Interval == CandleInterval.FiveMinutes && Ist.DateOf(c.Start) == Dec22).ToArray();
        Assert.Equal(expected.Length, result.Count);
        Assert.Equal(expected.Select(c => c.Start), result.Select(c => c.Start));
    }

    [Fact]
    public async Task Candles_are_strictly_ascending_with_no_duplicates()
    {
        IReadOnlyList<Candle> result = await Get(Nifty, CandleInterval.FiveMinutes, Nov30, Dec22.AddDays(1));

        Assert.Equal(15, result.Count);
        for (int i = 1; i < result.Count; i++)
        {
            Assert.True(result[i].Start > result[i - 1].Start, $"candle {i} does not start after candle {i - 1}");
        }
    }

    [Fact]
    public async Task Every_start_is_expressed_in_IST()
    {
        IReadOnlyList<Candle> result = await Get(Nifty, CandleInterval.FiveMinutes, Dec22, Dec22.AddDays(1));

        Assert.NotEmpty(result);
        Assert.All(result, c => Assert.Equal(Ist.Offset, c.Start.Offset));
        Assert.Equal(new TimeOnly(9, 15), Ist.TimeOf(result[0].Start));
    }

    [Fact]
    public async Task Prices_and_volume_survive_exactly()
    {
        IReadOnlyList<Candle> result = await Get(Nifty, CandleInterval.FiveMinutes, Dec22, Dec22.AddDays(1));
        Candle[] expected = Seed.Where(c => c.Instrument == Nifty && c.Interval == CandleInterval.FiveMinutes && Ist.DateOf(c.Start) == Dec22).ToArray();

        Assert.Equal(expected.Select(c => (c.Open, c.High, c.Low, c.Close, c.Volume)), result.Select(c => (c.Open, c.High, c.Low, c.Close, c.Volume)));
        Assert.All(result, c => Assert.Equal(Nifty, c.Instrument));
        Assert.All(result, c => Assert.Equal(CandleInterval.FiveMinutes, c.Interval));
    }

    [Fact]
    public async Task The_window_includes_its_start_and_excludes_its_end()
    {
        ICandleSource source = CreateSource(Seed);
        DateTimeOffset from = Ist.At(Dec22, new TimeOnly(9, 20));
        DateTimeOffset to = Ist.At(Dec22, new TimeOnly(9, 30));

        IReadOnlyList<Candle> result = await source.GetCandlesAsync(Nifty, CandleInterval.FiveMinutes, from, to, CancellationToken.None);

        Assert.Equal([from, Ist.At(Dec22, new TimeOnly(9, 25))], result.Select(c => c.Start));
    }

    [Fact]
    public async Task Other_instruments_and_intervals_are_not_mixed_in()
    {
        IReadOnlyList<Candle> sensex = await Get(InstrumentRef.Spot(Underlying.Sensex), CandleInterval.FiveMinutes, Dec22, Dec22.AddDays(1));
        IReadOnlyList<Candle> fifteen = await Get(Nifty, CandleInterval.FifteenMinutes, Dec22, Dec22.AddDays(1));

        Assert.Equal(2, sensex.Count);
        Assert.All(sensex, c => Assert.Equal(Underlying.Sensex, c.Instrument.Underlying));
        Assert.Equal(2, fifteen.Count);
        Assert.All(fifteen, c => Assert.Equal(CandleInterval.FifteenMinutes, c.Interval));
    }

    [Fact]
    public async Task A_window_that_spans_a_month_end_returns_both_months()
    {
        IReadOnlyList<Candle> result = await Get(Nifty, CandleInterval.FiveMinutes, Nov30, Dec01.AddDays(1));

        Assert.Equal(6, result.Count);
        Assert.Equal(new DateOnly(2026, 11, 30), Ist.DateOf(result[0].Start));
        Assert.Equal(Dec01, Ist.DateOf(result[^1].Start));
    }

    [Fact]
    public async Task A_window_with_no_candles_is_empty_and_gaps_are_not_filled()
    {
        IReadOnlyList<Candle> result = await Get(Nifty, CandleInterval.FiveMinutes, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 11));

        Assert.Empty(result);
    }

    [Fact]
    public async Task An_empty_or_reversed_window_returns_nothing()
    {
        ICandleSource source = CreateSource(Seed);
        DateTimeOffset t = Ist.At(Dec22, new TimeOnly(9, 15));

        Assert.Empty(await source.GetCandlesAsync(Nifty, CandleInterval.FiveMinutes, t, t, CancellationToken.None));
        Assert.Empty(await source.GetCandlesAsync(Nifty, CandleInterval.FiveMinutes, t.AddHours(1), t, CancellationToken.None));
    }
}
