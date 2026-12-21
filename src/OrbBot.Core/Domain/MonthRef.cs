using System.Globalization;
using OrbBot.Core.Time;

namespace OrbBot.Core.Domain;

/// <summary>A calendar month in IST. Candle archives hold one file per instrument, interval and month.</summary>
/// <param name="Year">The year.</param>
/// <param name="Month">The month, 1 to 12.</param>
public readonly record struct MonthRef(int Year, int Month) : IComparable<MonthRef>
{
    /// <summary>Gets the first day of the month.</summary>
    public DateOnly FirstDay => new(Year, Month, 1);

    /// <summary>Gets the last day of the month.</summary>
    public DateOnly LastDay => FirstDay.AddMonths(1).AddDays(-1);

    /// <summary>Gets the month that contains a date.</summary>
    /// <param name="date">An IST date.</param>
    /// <returns>Its month.</returns>
    public static MonthRef Of(DateOnly date) => new(date.Year, date.Month);

    /// <summary>Gets the month that contains a timestamp, in IST.</summary>
    /// <param name="time">A timestamp.</param>
    /// <returns>Its IST month.</returns>
    public static MonthRef Of(DateTimeOffset time) => Of(Ist.DateOf(time));

    /// <summary>Lists every month from the month of <paramref name="from"/> to the month of <paramref name="to"/>.</summary>
    /// <param name="from">The first date.</param>
    /// <param name="to">The last date, inclusive.</param>
    /// <returns>The months in order; empty if <paramref name="to"/> is before <paramref name="from"/>.</returns>
    public static IReadOnlyList<MonthRef> Between(DateOnly from, DateOnly to)
    {
        var months = new List<MonthRef>();
        for (MonthRef month = Of(from); month <= Of(to); month = month.Next())
        {
            months.Add(month);
        }

        return months;
    }

    /// <summary>Gets the following month.</summary>
    /// <returns>The next month.</returns>
    public MonthRef Next() => Of(FirstDay.AddMonths(1));

    /// <inheritdoc />
    public int CompareTo(MonthRef other) => (Year * 12) + Month - ((other.Year * 12) + other.Month);

    /// <summary>Compares two months.</summary>
    /// <param name="left">The first month.</param>
    /// <param name="right">The second month.</param>
    /// <returns>True when <paramref name="left"/> is earlier.</returns>
    public static bool operator <(MonthRef left, MonthRef right) => left.CompareTo(right) < 0;

    /// <summary>Compares two months.</summary>
    /// <param name="left">The first month.</param>
    /// <param name="right">The second month.</param>
    /// <returns>True when <paramref name="left"/> is later.</returns>
    public static bool operator >(MonthRef left, MonthRef right) => left.CompareTo(right) > 0;

    /// <summary>Compares two months.</summary>
    /// <param name="left">The first month.</param>
    /// <param name="right">The second month.</param>
    /// <returns>True when <paramref name="left"/> is earlier or the same.</returns>
    public static bool operator <=(MonthRef left, MonthRef right) => left.CompareTo(right) <= 0;

    /// <summary>Compares two months.</summary>
    /// <param name="left">The first month.</param>
    /// <param name="right">The second month.</param>
    /// <returns>True when <paramref name="left"/> is later or the same.</returns>
    public static bool operator >=(MonthRef left, MonthRef right) => left.CompareTo(right) >= 0;

    /// <summary>Formats the month as <c>yyyy-MM</c>, the form used in file names.</summary>
    /// <returns>The text form.</returns>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Year:D4}-{Month:D2}");
}
