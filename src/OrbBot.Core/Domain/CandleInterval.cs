namespace OrbBot.Core.Domain;

/// <summary>A candle length. The numeric value is the length in minutes.</summary>
public enum CandleInterval
{
    /// <summary>One minute; used to simulate exits in backtests.</summary>
    OneMinute = 1,

    /// <summary>Five minutes; the confirmation candle.</summary>
    FiveMinutes = 5,

    /// <summary>Fifteen minutes; the range candle and the alternative confirmation candle.</summary>
    FifteenMinutes = 15,
}

/// <summary>Helpers for <see cref="CandleInterval"/>.</summary>
public static class CandleIntervalExtensions
{
    /// <summary>Gets the length of an interval.</summary>
    /// <param name="interval">The interval.</param>
    /// <returns>The length as a time span.</returns>
    public static TimeSpan Length(this CandleInterval interval) => TimeSpan.FromMinutes((int)interval);
}
