using OrbBot.Core.Domain;

namespace OrbBot.Adapters.Fyers;

/// <summary>
/// Translates canonical instruments to Fyers symbols and back. The Fyers symbol format stays inside this adapter;
/// nothing outside it ever sees <c>NSE:NIFTY50-INDEX</c>. Only spot indices are mapped here; contracts come with the
/// instrument catalog in a later phase.
/// </summary>
public static class FyersSymbolMapper
{
    // Canonical underlying code -> the index name Fyers uses in its symbols.
    private static readonly (Exchange Exchange, string Code, string FyersName)[] Indices =
    [
        (Exchange.Nse, "NIFTY", "NIFTY50"),
        (Exchange.Nse, "BANKNIFTY", "NIFTYBANK"),
        (Exchange.Bse, "SENSEX", "SENSEX"),
    ];

    /// <summary>Maps a canonical instrument to its Fyers symbol.</summary>
    /// <param name="instrument">The canonical instrument.</param>
    /// <param name="symbol">The Fyers symbol, such as <c>NSE:NIFTY50-INDEX</c>.</param>
    /// <returns>False when this adapter cannot map the instrument.</returns>
    public static bool TryToFyers(InstrumentRef instrument, out string symbol)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        symbol = string.Empty;

        if (instrument.Kind != InstrumentKind.Index)
        {
            return false;
        }

        foreach ((Exchange exchange, string code, string name) in Indices)
        {
            if (exchange == instrument.Underlying.Exchange && string.Equals(code, instrument.Underlying.Code, StringComparison.OrdinalIgnoreCase))
            {
                symbol = $"{ExchangePrefix(exchange)}:{name}-INDEX";
                return true;
            }
        }

        return false;
    }

    /// <summary>Maps a Fyers symbol back to a canonical instrument.</summary>
    /// <param name="symbol">A Fyers index symbol.</param>
    /// <param name="instrument">The canonical instrument.</param>
    /// <returns>False when the symbol is not a known index.</returns>
    public static bool TryFromFyers(string symbol, out InstrumentRef? instrument)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        instrument = null;

        foreach ((Exchange exchange, string code, string name) in Indices)
        {
            if (string.Equals(symbol, $"{ExchangePrefix(exchange)}:{name}-INDEX", StringComparison.OrdinalIgnoreCase))
            {
                instrument = InstrumentRef.Spot(new Underlying(code, exchange, InstrumentKind.Index));
                return true;
            }
        }

        return false;
    }

    /// <summary>Gets the Fyers resolution string for a candle length.</summary>
    /// <param name="interval">The candle length.</param>
    /// <returns><c>1</c>, <c>5</c> or <c>15</c>: minutes, which is how Fyers names intraday resolutions.</returns>
    public static string Resolution(CandleInterval interval) => ((int)interval).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string ExchangePrefix(Exchange exchange) => exchange switch
    {
        Exchange.Nse => "NSE",
        Exchange.Bse => "BSE",
        Exchange.Mcx => "MCX",
        _ => throw new ArgumentOutOfRangeException(nameof(exchange), exchange, "Unknown exchange"),
    };
}
