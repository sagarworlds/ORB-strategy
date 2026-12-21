namespace OrbBot.Core.Time;

/// <summary>
/// Helpers for Indian Standard Time. India has no daylight saving, so a fixed +05:30 offset is exact.
/// A fixed offset also avoids depending on the machine's time-zone database, which keeps results
/// identical on every host (spec section 2: deterministic engines, all times IST).
/// </summary>
public static class Ist
{
    /// <summary>The IST offset from UTC, +05:30.</summary>
    public static readonly TimeSpan Offset = new(5, 30, 0);

    /// <summary>Builds an IST timestamp from a trading date and a time of day.</summary>
    /// <param name="date">The trading date.</param>
    /// <param name="time">The wall-clock time in IST.</param>
    /// <returns>The timestamp carrying the +05:30 offset.</returns>
    public static DateTimeOffset At(DateOnly date, TimeOnly time) => new(date.ToDateTime(time), Offset);

    /// <summary>Converts any timestamp to IST.</summary>
    /// <param name="value">The timestamp to convert.</param>
    /// <returns>The same instant expressed with the +05:30 offset.</returns>
    public static DateTimeOffset ToIst(DateTimeOffset value) => value.ToOffset(Offset);

    /// <summary>Gets the IST calendar date of a timestamp.</summary>
    /// <param name="value">The timestamp.</param>
    /// <returns>The date in IST.</returns>
    public static DateOnly DateOf(DateTimeOffset value) => DateOnly.FromDateTime(ToIst(value).DateTime);

    /// <summary>Gets the IST wall-clock time of a timestamp.</summary>
    /// <param name="value">The timestamp.</param>
    /// <returns>The time of day in IST.</returns>
    public static TimeOnly TimeOf(DateTimeOffset value) => TimeOnly.FromDateTime(ToIst(value).DateTime);
}
