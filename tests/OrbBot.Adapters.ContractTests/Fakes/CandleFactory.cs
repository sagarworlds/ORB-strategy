using OrbBot.Core.Domain;
using OrbBot.Core.Time;

namespace OrbBot.Adapters.ContractTests.Fakes;

/// <summary>Builds valid candles with decimal prices, so exactness is tested, not just whole numbers.</summary>
public static class CandleFactory
{
    /// <summary>Makes a candle at a date and IST time of day. Prices derive from <paramref name="seedPrice"/>.</summary>
    public static Candle Make(Underlying underlying, CandleInterval interval, DateOnly date, string time, decimal seedPrice, long volume = 1_000)
    {
        TimeOnly at = TimeOnly.Parse(time, System.Globalization.CultureInfo.InvariantCulture);
        return new Candle(
            InstrumentRef.Spot(underlying),
            interval,
            Ist.At(date, at),
            seedPrice,
            seedPrice + 3.35m,
            seedPrice - 2.15m,
            seedPrice + 1.10m,
            volume);
    }

    /// <summary>Makes consecutive candles starting at a time, one interval apart.</summary>
    public static IEnumerable<Candle> Series(Underlying underlying, CandleInterval interval, DateOnly date, string firstStart, int count, decimal firstPrice)
    {
        DateTimeOffset start = Ist.At(date, TimeOnly.Parse(firstStart, System.Globalization.CultureInfo.InvariantCulture));
        for (int i = 0; i < count; i++)
        {
            DateTimeOffset t = start + (i * interval.Length());
            yield return Make(underlying, interval, date, Ist.TimeOf(t).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), firstPrice + (i * 0.55m), 1_000 + i);
        }
    }
}
