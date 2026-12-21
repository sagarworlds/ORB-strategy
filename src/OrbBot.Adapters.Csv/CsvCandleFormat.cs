using System.Globalization;
using OrbBot.Core.Domain;
using OrbBot.Core.Time;

namespace OrbBot.Adapters.Csv;

/// <summary>
/// The candle CSV format (spec section 6): <c>start_ist,open,high,low,close,volume</c>, with the start as an
/// ISO 8601 time that carries the +05:30 offset. Volume may be empty.
/// </summary>
public static class CsvCandleFormat
{
    /// <summary>The header line every file starts with.</summary>
    public const string Header = "start_ist,open,high,low,close,volume";

    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:sszzz";

    /// <summary>Formats a candle as one CSV line, with the start in IST.</summary>
    /// <param name="candle">The candle.</param>
    /// <returns>The line without a line break.</returns>
    public static string Format(Candle candle)
    {
        ArgumentNullException.ThrowIfNull(candle);
        return string.Join(
            ',',
            Ist.ToIst(candle.Start).ToString(TimeFormat, CultureInfo.InvariantCulture),
            candle.Open.ToString(CultureInfo.InvariantCulture),
            candle.High.ToString(CultureInfo.InvariantCulture),
            candle.Low.ToString(CultureInfo.InvariantCulture),
            candle.Close.ToString(CultureInfo.InvariantCulture),
            candle.Volume?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
    }

    /// <summary>Parses one CSV line.</summary>
    /// <param name="line">The line, without the header.</param>
    /// <param name="instrument">The instrument the file belongs to.</param>
    /// <param name="interval">The candle length the file holds.</param>
    /// <param name="candle">The parsed candle when parsing succeeded.</param>
    /// <param name="error">What is wrong when parsing failed.</param>
    /// <returns>True when the line parsed.</returns>
    public static bool TryParse(string line, InstrumentRef instrument, CandleInterval interval, out Candle? candle, out string? error)
    {
        ArgumentNullException.ThrowIfNull(line);
        candle = null;
        string[] fields = line.Split(',');
        if (fields.Length != 6)
        {
            error = $"expected 6 fields but found {fields.Length}";
            return false;
        }

        if (!DateTimeOffset.TryParseExact(fields[0], TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset start))
        {
            error = $"'{fields[0]}' is not a time like 2026-12-22T09:15:00+05:30";
            return false;
        }

        if (start.Offset != Ist.Offset)
        {
            error = $"'{fields[0]}' must carry the +05:30 offset";
            return false;
        }

        var prices = new decimal[4];
        for (int i = 0; i < prices.Length; i++)
        {
            if (!decimal.TryParse(fields[i + 1], NumberStyles.Number, CultureInfo.InvariantCulture, out prices[i]))
            {
                error = $"'{fields[i + 1]}' is not a price";
                return false;
            }
        }

        long? volume = null;
        if (fields[5].Length > 0)
        {
            if (!long.TryParse(fields[5], NumberStyles.None, CultureInfo.InvariantCulture, out long parsedVolume))
            {
                error = $"'{fields[5]}' is not a volume";
                return false;
            }

            volume = parsedVolume;
        }

        candle = new Candle(instrument, interval, start, prices[0], prices[1], prices[2], prices[3], volume);
        error = null;
        return true;
    }
}
