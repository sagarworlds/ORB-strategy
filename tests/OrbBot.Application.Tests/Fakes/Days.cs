using System.Globalization;
using OrbBot.Core.Domain;
using OrbBot.Core.Time;

namespace OrbBot.Application.Tests.Fakes;

/// <summary>Builds the candles of a trading day. Worked example: NIFTY L 25,800, H 25,880 (M 25,840); two 5-minute closes above H complete a signal at 09:40.</summary>
internal static class Days
{
    public static readonly DateOnly Tuesday = new(2026, 12, 22);

    private static DateTimeOffset At(DateOnly date, string time) => Ist.At(date, TimeOnly.Parse(time, CultureInfo.InvariantCulture));

    public static Candle Candle(Underlying u, CandleInterval interval, DateOnly date, string start, decimal open, decimal high, decimal low, decimal close) =>
        new(InstrumentRef.Spot(u), interval, At(date, start), open, high, low, close);

    public static Candle Range(Underlying u, DateOnly date, decimal high, decimal low) =>
        Candle(u, CandleInterval.FifteenMinutes, date, "09:15", low, high, low, high);

    public static Candle Five(Underlying u, DateOnly date, string start, decimal close) =>
        Candle(u, CandleInterval.FiveMinutes, date, start, close, close, close, close);

    /// <summary>Flat candles at one price, one per interval step, from the first start to the last start inclusive; specific starts can be replaced.</summary>
    public static IEnumerable<Candle> Flat(Underlying u, CandleInterval interval, DateOnly date, string first, string last, decimal price, IReadOnlyDictionary<string, (decimal High, decimal Low)>? spikes = null)
    {
        for (DateTimeOffset t = At(date, first); t <= At(date, last); t += interval.Length())
        {
            string key = Ist.TimeOf(t).ToString("HH:mm", CultureInfo.InvariantCulture);
            (decimal high, decimal low) = spikes is not null && spikes.TryGetValue(key, out (decimal High, decimal Low) s) ? s : (price, price);
            yield return Candle(u, interval, date, key, price, Math.Max(price, high), Math.Min(price, low), price);
        }
    }

    /// <summary>The NIFTY worked example: range, two closes above H, then 1-minute candles from 09:40 to 15:14.</summary>
    public static List<Candle> NiftyWorkedExample(DateOnly date, IReadOnlyDictionary<string, (decimal High, decimal Low)>? spikes = null, bool withOneMinute = true, bool withFiveMinuteExits = false)
    {
        Underlying nifty = Underlying.Nifty;
        var candles = new List<Candle>
        {
            Range(nifty, date, 25_880m, 25_800m),
            Five(nifty, date, "09:30", 25_890m),
            Five(nifty, date, "09:35", 25_900m),
        };

        if (withOneMinute)
        {
            candles.AddRange(Flat(nifty, CandleInterval.OneMinute, date, "09:40", "15:14", 25_900m, spikes));
        }

        if (withFiveMinuteExits)
        {
            candles.AddRange(Flat(nifty, CandleInterval.FiveMinutes, date, "09:40", "15:10", 25_900m, spikes));
        }

        return candles;
    }
}
