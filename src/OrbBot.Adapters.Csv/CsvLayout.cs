using System.Text.RegularExpressions;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;

namespace OrbBot.Adapters.Csv;

/// <summary>Where candle files live: <c>{root}/{CODE}_{1m|5m|15m}_{yyyy-MM}.csv</c>, one per instrument, interval and month.</summary>
public static partial class CsvLayout
{
    /// <summary>Gets the file name for a month of candles.</summary>
    /// <param name="instrument">The instrument; only spot indices are supported.</param>
    /// <param name="interval">The candle length.</param>
    /// <param name="month">The month.</param>
    /// <returns>The file name without a directory.</returns>
    /// <exception cref="MarketDataException">The instrument cannot be stored in this layout.</exception>
    public static string FileName(InstrumentRef instrument, CandleInterval interval, MonthRef month)
    {
        ArgumentNullException.ThrowIfNull(instrument);

        if (instrument.Kind != InstrumentKind.Index)
        {
            throw new MarketDataException(MarketDataFailure.InvalidRequest, $"The CSV layout stores spot indices only, not {instrument.Kind} instruments ({instrument.Underlying.Code}).");
        }

        // The code becomes part of a path, so only plain identifiers are allowed.
        if (!SafeCode().IsMatch(instrument.Underlying.Code))
        {
            throw new MarketDataException(MarketDataFailure.InvalidRequest, $"'{instrument.Underlying.Code}' is not usable in a file name; use letters, digits, '-' or '_'.");
        }

        return $"{instrument.Underlying.Code}_{IntervalCode(interval)}_{month}.csv";
    }

    /// <summary>Gets the short interval code used in file names and on the command line.</summary>
    /// <param name="interval">The candle length.</param>
    /// <returns><c>1m</c>, <c>5m</c> or <c>15m</c>.</returns>
    public static string IntervalCode(CandleInterval interval) => $"{(int)interval}m";

    /// <summary>Reads an interval code.</summary>
    /// <param name="code">Text such as <c>5m</c>.</param>
    /// <param name="interval">The interval when the code is valid.</param>
    /// <returns>True when the code is one of <c>1m</c>, <c>5m</c>, <c>15m</c>.</returns>
    public static bool TryParseInterval(string code, out CandleInterval interval)
    {
        ArgumentNullException.ThrowIfNull(code);
        foreach (CandleInterval candidate in Enum.GetValues<CandleInterval>())
        {
            if (string.Equals(code, IntervalCode(candidate), StringComparison.OrdinalIgnoreCase))
            {
                interval = candidate;
                return true;
            }
        }

        interval = default;
        return false;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]+$")]
    private static partial Regex SafeCode();
}
