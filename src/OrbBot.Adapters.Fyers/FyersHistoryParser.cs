using System.Globalization;
using System.Text.Json;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Time;

namespace OrbBot.Adapters.Fyers;

/// <summary>
/// Turns a Fyers history response into canonical candles. The response layout assumed here is documented, with what is
/// still unverified, in <c>docs/adapters/fyers.md</c>.
/// </summary>
public static class FyersHistoryParser
{
    private static readonly TimeOnly SessionOpen = new(9, 0);
    private static readonly TimeOnly SessionClose = new(15, 30);

    /// <summary>Parses a response body.</summary>
    /// <param name="json">The response text.</param>
    /// <param name="instrument">The instrument that was requested.</param>
    /// <param name="interval">The candle length that was requested.</param>
    /// <returns>Candles strictly ascending by start, with every start in IST. Empty when Fyers reports no data.</returns>
    /// <exception cref="MarketDataException">The response is an error, malformed, inconsistent or out of order.</exception>
    public static IReadOnlyList<Candle> Parse(string json, InstrumentRef instrument, CandleInterval interval)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(instrument);

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            string status = root.TryGetProperty("s", out JsonElement s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? string.Empty : string.Empty;

            return status switch
            {
                "ok" => ParseCandles(root, instrument, interval),
                "no_data" => [],
                "error" => throw FromErrorBody(root),
                _ => throw new MarketDataException(MarketDataFailure.DataCorrupt, $"Fyers response has no recognisable status ('s' was '{status}')."),
            };
        }
        catch (JsonException ex)
        {
            throw new MarketDataException(MarketDataFailure.DataCorrupt, $"Fyers response is not valid JSON: {ex.Message}", ex);
        }
    }

    /// <summary>Maps a Fyers error body to the failure kind callers act on.</summary>
    /// <param name="root">The parsed response.</param>
    /// <returns>The exception to throw.</returns>
    public static MarketDataException FromErrorBody(JsonElement root)
    {
        int code = root.TryGetProperty("code", out JsonElement c) && c.TryGetInt32(out int parsed) ? parsed : 0;
        string message = root.TryGetProperty("message", out JsonElement m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? string.Empty : string.Empty;

        MarketDataFailure failure = code switch
        {
            -15 or -16 => MarketDataFailure.LoginRequired,
            429 or -429 => MarketDataFailure.RateLimited,
            -300 => MarketDataFailure.InvalidRequest,
            _ => MarketDataFailure.ProviderError,
        };

        return new MarketDataException(failure, $"Fyers returned error {code}: {message}");
    }

    private static List<Candle> ParseCandles(JsonElement root, InstrumentRef instrument, CandleInterval interval)
    {
        if (!root.TryGetProperty("candles", out JsonElement array) || array.ValueKind != JsonValueKind.Array)
        {
            throw new MarketDataException(MarketDataFailure.DataCorrupt, "Fyers response says ok but has no 'candles' array.");
        }

        var candles = new List<Candle>();
        int index = 0;
        foreach (JsonElement row in array.EnumerateArray())
        {
            index++;
            Candle candle = ParseRow(row, instrument, interval, index);

            string? problem = CandleValidator.FindProblem(candle)
                ?? (candles.Count > 0 && candle.Start <= candles[^1].Start ? "candles are not strictly ascending" : null)
                ?? SessionProblem(candle);
            if (problem is not null)
            {
                throw new MarketDataException(MarketDataFailure.DataCorrupt, $"Fyers candle {index} ({Ist.ToIst(candle.Start):yyyy-MM-dd HH:mm}): {problem}.");
            }

            candles.Add(candle);
        }

        return candles;
    }

    private static Candle ParseRow(JsonElement row, InstrumentRef instrument, CandleInterval interval, int index)
    {
        if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 5)
        {
            throw new MarketDataException(MarketDataFailure.DataCorrupt, $"Fyers candle {index} must be an array of [time, open, high, low, close, volume].");
        }

        JsonElement[] cells = row.EnumerateArray().ToArray();
        if (cells[0].ValueKind != JsonValueKind.Number || !cells[0].TryGetInt64(out long epochSeconds))
        {
            throw new MarketDataException(MarketDataFailure.DataCorrupt, $"Fyers candle {index} has a time that is not a whole number of seconds.");
        }

        var prices = new decimal[4];
        for (int i = 0; i < prices.Length; i++)
        {
            if (cells[i + 1].ValueKind != JsonValueKind.Number || !cells[i + 1].TryGetDecimal(out prices[i]))
            {
                throw new MarketDataException(MarketDataFailure.DataCorrupt, $"Fyers candle {index} has a price that is not a number.");
            }
        }

        long? volume = cells.Length > 5 && cells[5].ValueKind == JsonValueKind.Number && cells[5].TryGetInt64(out long v) ? v : null;
        DateTimeOffset start = Ist.ToIst(DateTimeOffset.FromUnixTimeSeconds(epochSeconds));
        return new Candle(instrument, interval, start, prices[0], prices[1], prices[2], prices[3], volume);
    }

    /// <summary>
    /// Safety net for the one assumption we cannot verify offline: that Fyers sends UTC epoch seconds. An index trades
    /// 09:15-15:30 IST, so a candle outside the session means the timestamps are shifted, and every comparison against
    /// the opening range would silently be wrong. Better to stop.
    /// </summary>
    private static string? SessionProblem(Candle candle)
    {
        if (candle.Instrument.Kind != InstrumentKind.Index || candle.Instrument.Underlying.Exchange is not (Exchange.Nse or Exchange.Bse))
        {
            return null;
        }

        TimeOnly time = Ist.TimeOf(candle.Start);
        return time < SessionOpen || time >= SessionClose
            ? string.Create(CultureInfo.InvariantCulture, $"starts at {time:HH:mm} IST, outside the 09:15-15:30 session; the timestamps may not be UTC epoch seconds")
            : null;
    }
}
