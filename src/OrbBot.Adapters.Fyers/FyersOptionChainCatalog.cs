using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Throttling;

namespace OrbBot.Adapters.Fyers;

/// <summary>
/// Expiries, strikes and option symbols from the Fyers option chain (spec section 4.4). Expiries come from a first call; the
/// strikes of one expiry from a second call that names that expiry, so a strike is never matched to the wrong expiry by
/// assumption. Lot sizes and tick sizes are not in the chain, so <see cref="GetContractAsync"/> refuses rather than invent
/// them; the instrument master is needed for that before orders are placed. Response layout is unverified (see
/// <c>docs/adapters/fyers.md</c>); everything is checked, and any doubt becomes an error the alert reports.
/// </summary>
public sealed class FyersOptionChainCatalog : IInstrumentCatalog, IFyersSymbolResolver
{
    /// <summary>A weekly expiry should be within this many days; farther means the data is not what we think it is.</summary>
    private const int MaxDaysToNearestExpiry = 14;

    /// <summary>How many strikes either side of the money to ask for.</summary>
    private const int StrikeCount = 20;

    private readonly FyersOptions _options;
    private readonly FyersHttp _http;
    private readonly object _gate = new();
    private readonly Dictionary<string, List<ChainExpiry>> _expiries = [];
    private readonly Dictionary<(string Code, DateOnly Expiry, decimal Strike, OptionRight Right), string> _symbols = [];

    /// <summary>Creates the catalog.</summary>
    /// <param name="http">The HTTP client.</param>
    /// <param name="options">Validated options.</param>
    /// <param name="credentials">Supplies the <c>Authorization</c> header value.</param>
    /// <param name="throttle">Enforces the call limits; share one instance with the other Fyers clients.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="logger">Logger.</param>
    public FyersOptionChainCatalog(HttpClient http, FyersOptions options, IFyersCredentials credentials, CallThrottle throttle, TimeProvider clock, ILogger<FyersOptionChainCatalog> logger)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(throttle);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);
        _options = options;
        _http = new FyersHttp(http, options, credentials, throttle, clock, logger);
    }

    /// <inheritdoc />
    public async Task<DateOnly> GetNearestExpiryAsync(Underlying underlying, DateOnly tradeDate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(underlying);
        List<ChainExpiry> expiries = await LoadExpiriesAsync(underlying, ct).ConfigureAwait(false);

        DateOnly? nearest = expiries.Select(e => e.Date).Where(d => d >= tradeDate).Order().Cast<DateOnly?>().FirstOrDefault();
        if (nearest is null)
        {
            throw new MarketDataException(MarketDataFailure.DataCorrupt, $"Fyers lists no {underlying.Code} expiry on or after {tradeDate:yyyy-MM-dd}.");
        }

        if (nearest.Value.DayNumber - tradeDate.DayNumber > MaxDaysToNearestExpiry)
        {
            throw new MarketDataException(MarketDataFailure.DataCorrupt, $"The nearest {underlying.Code} expiry Fyers lists is {nearest:yyyy-MM-dd}, more than {MaxDaysToNearestExpiry} days after {tradeDate:yyyy-MM-dd}; refusing to trade on that.");
        }

        return nearest.Value;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<decimal>> GetStrikesAsync(Underlying underlying, DateOnly expiry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(underlying);
        List<ChainExpiry> expiries = await LoadExpiriesAsync(underlying, ct).ConfigureAwait(false);
        ChainExpiry chosen = expiries.FirstOrDefault(e => e.Date == expiry);
        if (chosen.Epoch is null)
        {
            throw new MarketDataException(MarketDataFailure.InvalidRequest, $"Fyers does not list a {underlying.Code} expiry on {expiry:yyyy-MM-dd}.");
        }

        if (!FyersSymbolMapper.TryToFyers(InstrumentRef.Spot(underlying), out string indexSymbol))
        {
            throw new MarketDataException(MarketDataFailure.InvalidRequest, $"The Fyers adapter cannot map {underlying.Code} to an index symbol.");
        }

        var uri = new Uri(_options.BaseUrl, $"/data/options-chain-v3?symbol={Uri.EscapeDataString(indexSymbol)}&strikecount={StrikeCount.ToString(CultureInfo.InvariantCulture)}&timestamp={Uri.EscapeDataString(chosen.Epoch)}");
        IReadOnlyList<ChainRow> rows = await _http.GetAsync(uri, $"option chain {indexSymbol} {expiry:yyyy-MM-dd}", ParseRows, ct).ConfigureAwait(false);

        lock (_gate)
        {
            foreach (ChainRow row in rows)
            {
                _symbols[(underlying.Code, expiry, row.Strike, row.Right)] = row.Symbol;
            }
        }

        return rows.Select(r => r.Strike).Distinct().Order().ToArray();
    }

    /// <inheritdoc />
    /// <exception cref="MarketDataException">Always: lot size and tick size are not in the option chain.</exception>
    public Task<Contract> GetContractAsync(InstrumentRef instrument, CancellationToken ct) =>
        throw new MarketDataException(
            MarketDataFailure.InvalidRequest,
            "Lot size and tick size are not available from the Fyers option chain; they are needed from the instrument master before orders are placed (Phase 5).");

    /// <inheritdoc />
    public bool TryResolve(InstrumentRef instrument, out string symbol)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        symbol = string.Empty;
        if (instrument.Kind != InstrumentKind.Option || instrument.Expiry is null || instrument.Strike is null || instrument.Right is null)
        {
            return false;
        }

        lock (_gate)
        {
            return _symbols.TryGetValue((instrument.Underlying.Code, instrument.Expiry.Value, instrument.Strike.Value, instrument.Right.Value), out symbol!);
        }
    }

    /// <summary>Reads the option rows of a chain response. Rows that are not options (the index itself) are skipped.</summary>
    /// <param name="json">The response body.</param>
    /// <returns>The call and put rows with their symbols.</returns>
    /// <exception cref="MarketDataException">The response is an error or not the expected shape.</exception>
    public static IReadOnlyList<ChainRow> ParseRows(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement data = DataOf(document.RootElement);
            if (!data.TryGetProperty("optionsChain", out JsonElement chain) || chain.ValueKind != JsonValueKind.Array)
            {
                throw new MarketDataException(MarketDataFailure.DataCorrupt, "Fyers option chain has no 'optionsChain' list.");
            }

            var rows = new List<ChainRow>();
            foreach (JsonElement item in chain.EnumerateArray())
            {
                string type = item.TryGetProperty("option_type", out JsonElement t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? string.Empty : string.Empty;
                string symbol = item.TryGetProperty("symbol", out JsonElement s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? string.Empty : string.Empty;
                OptionRight? right = type switch { "CE" => OptionRight.Call, "PE" => OptionRight.Put, _ => null };
                if (right is null)
                {
                    continue;
                }

                if (symbol.Length == 0 || !item.TryGetProperty("strike_price", out JsonElement k) || k.ValueKind != JsonValueKind.Number || !k.TryGetDecimal(out decimal strike) || strike <= 0)
                {
                    throw new MarketDataException(MarketDataFailure.DataCorrupt, "Fyers option chain has an option row without a symbol or a positive strike.");
                }

                rows.Add(new ChainRow(symbol, strike, right.Value));
            }

            if (rows.Count == 0)
            {
                throw new MarketDataException(MarketDataFailure.DataCorrupt, "Fyers option chain has no call or put rows.");
            }

            return rows;
        }
        catch (JsonException ex)
        {
            throw new MarketDataException(MarketDataFailure.DataCorrupt, $"Fyers option chain is not valid JSON: {ex.Message}", ex);
        }
    }

    /// <summary>Reads the listed expiries of a chain response.</summary>
    /// <param name="json">The response body.</param>
    /// <returns>Each expiry with the epoch text Fyers wants back to select it.</returns>
    /// <exception cref="MarketDataException">The response is an error or not the expected shape.</exception>
    public static IReadOnlyList<ChainExpiry> ParseExpiries(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement data = DataOf(document.RootElement);
            if (!data.TryGetProperty("expiryData", out JsonElement list) || list.ValueKind != JsonValueKind.Array)
            {
                throw new MarketDataException(MarketDataFailure.DataCorrupt, "Fyers option chain has no 'expiryData' list.");
            }

            var expiries = new List<ChainExpiry>();
            foreach (JsonElement item in list.EnumerateArray())
            {
                string date = item.TryGetProperty("date", out JsonElement d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? string.Empty : string.Empty;
                string epoch = item.TryGetProperty("expiry", out JsonElement e) ? (e.ValueKind == JsonValueKind.String ? e.GetString() ?? string.Empty : e.ToString()) : string.Empty;
                if (!DateOnly.TryParseExact(date, "dd-MM-yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly parsed) || epoch.Length == 0)
                {
                    throw new MarketDataException(MarketDataFailure.DataCorrupt, "Fyers option chain has an expiry that is not a dd-MM-yyyy date with an epoch.");
                }

                expiries.Add(new ChainExpiry(parsed, epoch));
            }

            if (expiries.Count == 0)
            {
                throw new MarketDataException(MarketDataFailure.DataCorrupt, "Fyers option chain lists no expiries.");
            }

            return expiries;
        }
        catch (JsonException ex)
        {
            throw new MarketDataException(MarketDataFailure.DataCorrupt, $"Fyers option chain is not valid JSON: {ex.Message}", ex);
        }
    }

    private async Task<List<ChainExpiry>> LoadExpiriesAsync(Underlying underlying, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_expiries.TryGetValue(underlying.Code, out List<ChainExpiry>? known))
            {
                return known;
            }
        }

        if (!FyersSymbolMapper.TryToFyers(InstrumentRef.Spot(underlying), out string indexSymbol))
        {
            throw new MarketDataException(MarketDataFailure.InvalidRequest, $"The Fyers adapter cannot map {underlying.Code} to an index symbol.");
        }

        var uri = new Uri(_options.BaseUrl, $"/data/options-chain-v3?symbol={Uri.EscapeDataString(indexSymbol)}&strikecount=1");
        IReadOnlyList<ChainExpiry> loaded = await _http.GetAsync(uri, $"option chain expiries {indexSymbol}", ParseExpiries, ct).ConfigureAwait(false);

        var list = loaded.ToList();
        lock (_gate)
        {
            _expiries[underlying.Code] = list;
        }

        return list;
    }

    private static JsonElement DataOf(JsonElement root)
    {
        string status = root.TryGetProperty("s", out JsonElement s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? string.Empty : string.Empty;
        if (status == "error")
        {
            throw FyersHistoryParser.FromErrorBody(root);
        }

        return status == "ok" && root.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Object
            ? data
            : throw new MarketDataException(MarketDataFailure.DataCorrupt, "Fyers option chain response has no 'data' object.");
    }

    /// <summary>One listed expiry.</summary>
    /// <param name="Date">The expiry date.</param>
    /// <param name="Epoch">The epoch text Fyers uses to select that expiry.</param>
    public readonly record struct ChainExpiry(DateOnly Date, string Epoch);

    /// <summary>One call or put in the chain.</summary>
    /// <param name="Symbol">The Fyers symbol.</param>
    /// <param name="Strike">The strike.</param>
    /// <param name="Right">Call or put.</param>
    public sealed record ChainRow(string Symbol, decimal Strike, OptionRight Right);
}
