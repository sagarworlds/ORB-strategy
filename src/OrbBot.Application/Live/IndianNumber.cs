using System.Globalization;

namespace OrbBot.Application.Live;

/// <summary>Formats numbers the way the owner reads them: Indian digit grouping, such as 1,25,880. Rounding is for display only.</summary>
public static class IndianNumber
{
    /// <summary>Formats a number with Indian grouping.</summary>
    /// <param name="value">The number.</param>
    /// <param name="decimals">Digits after the point, rounded half away from zero.</param>
    /// <returns>For example <c>25,880</c>, <c>1,25,880.50</c> or <c>-1,234</c>.</returns>
    public static string Format(decimal value, int decimals = 0)
    {
        decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
        string text = Math.Abs(rounded).ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        int point = text.IndexOf('.', StringComparison.Ordinal);
        string whole = point < 0 ? text : text[..point];
        string fraction = point < 0 ? string.Empty : text[point..];

        string grouped = whole.Length <= 3 ? whole : Group(whole);
        return (rounded < 0 ? "-" : string.Empty) + grouped + fraction;
    }

    /// <summary>Formats an index level: no decimals when it is whole, otherwise up to two with trailing zeros trimmed.</summary>
    /// <param name="level">The level.</param>
    /// <returns>For example <c>25,840</c> or <c>25,840.5</c>.</returns>
    public static string Level(decimal level)
    {
        decimal rounded = Math.Round(level, 2, MidpointRounding.AwayFromZero);
        return rounded == Math.Truncate(rounded)
            ? Format(rounded)
            : Format(rounded, 2).TrimEnd('0');
    }

    private static string Group(string whole)
    {
        // The last three digits stay together, everything before them goes in pairs: 1,25,880.
        string last3 = whole[^3..];
        string rest = whole[..^3];
        var groups = new List<string>();
        for (int end = rest.Length; end > 0; end -= 2)
        {
            int start = Math.Max(0, end - 2);
            groups.Insert(0, rest[start..end]);
        }

        return string.Join(',', groups) + "," + last3;
    }
}
