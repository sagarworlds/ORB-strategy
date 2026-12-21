using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Throttling;
using OrbBot.Core.Time;

namespace OrbBot.Adapters.Fyers;

/// <summary>
/// Latest prices from Fyers by polling (spec section 5.1: without a stream the app polls quotes). Indices map through
/// <see cref="FyersSymbolMapper"/>; options through the catalog's resolver. Fyers gives no delta here, so the premium
/// estimate falls back to the configured default and the alert says so.
/// </summary>
public sealed class FyersQuoteClient : IQuoteSource
{
    private readonly FyersOptions _options;
    private readonly FyersHttp _http;
    private readonly IFyersSymbolResolver? _resolver;
    private readonly TimeProvider _clock;

    /// <summary>Creates the client.</summary>
    /// <param name="http">The HTTP client.</param>
    /// <param name="options">Validated options.</param>
    /// <param name="credentials">Supplies the <c>Authorization</c> header value.</param>
    /// <param name="throttle">Enforces the call limits; share one instance with the other Fyers clients.</param>
    /// <param name="resolver">Maps options to Fyers symbols; null when only indices are quoted.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="logger">Logger.</param>
    public FyersQuoteClient(HttpClient http, FyersOptions options, IFyersCredentials credentials, CallThrottle throttle, IFyersSymbolResolver? resolver, TimeProvider clock, ILogger<FyersQuoteClient> logger)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(throttle);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);
        _options = options;
        _http = new FyersHttp(http, options, credentials, throttle, clock, logger);
        _resolver = resolver;
        _clock = clock;
    }

    /// <inheritdoc />
    public async Task<Quote> GetQuoteAsync(InstrumentRef instrument, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        string symbol = ResolveSymbol(instrument);
        var uri = new Uri(_options.BaseUrl, "/data/quotes?symbols=" + Uri.EscapeDataString(symbol));
        decimal price = await _http.GetAsync(uri, $"quote {symbol}", body => ParseLastPrice(body, symbol), ct).ConfigureAwait(false);
        return new Quote(instrument, price, Ist.ToIst(_clock.GetUtcNow()));
    }

    /// <summary>Reads the last traded price of a symbol from a quotes response.</summary>
    /// <param name="json">The response body.</param>
    /// <param name="symbol">The Fyers symbol that was asked for.</param>
    /// <returns>The last traded price.</returns>
    /// <exception cref="MarketDataException">The response is an error, has no such symbol or no sensible price.</exception>
    public static decimal ParseLastPrice(string json, string symbol)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            string status = root.TryGetProperty("s", out JsonElement s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? string.Empty : string.Empty;
            if (status == "error")
            {
                throw FyersHistoryParser.FromErrorBody(root);
            }

            if (status != "ok" || !root.TryGetProperty("d", out JsonElement list) || list.ValueKind != JsonValueKind.Array)
            {
                throw new MarketDataException(MarketDataFailure.DataCorrupt, "Fyers quotes response has no 'd' list.");
            }

            foreach (JsonElement item in list.EnumerateArray())
            {
                string name = item.TryGetProperty("n", out JsonElement n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? string.Empty : string.Empty;
                if (!string.Equals(name, symbol, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (item.TryGetProperty("s", out JsonElement itemStatus) && itemStatus.ValueKind == JsonValueKind.String && itemStatus.GetString() == "error")
                {
                    throw new MarketDataException(MarketDataFailure.ProviderError, $"Fyers has no quote for {symbol}.");
                }

                if (item.TryGetProperty("v", out JsonElement v) && v.TryGetProperty("lp", out JsonElement lp) && lp.ValueKind == JsonValueKind.Number && lp.TryGetDecimal(out decimal price) && price > 0)
                {
                    return price;
                }

                throw new MarketDataException(MarketDataFailure.DataCorrupt, $"Fyers quote for {symbol} has no usable last price.");
            }

            throw new MarketDataException(MarketDataFailure.DataCorrupt, $"Fyers quotes response does not include {symbol}.");
        }
        catch (JsonException ex)
        {
            throw new MarketDataException(MarketDataFailure.DataCorrupt, $"Fyers quotes response is not valid JSON: {ex.Message}", ex);
        }
    }

    private string ResolveSymbol(InstrumentRef instrument)
    {
        if (instrument.Kind == InstrumentKind.Index && FyersSymbolMapper.TryToFyers(instrument, out string indexSymbol))
        {
            return indexSymbol;
        }

        if (instrument.Kind == InstrumentKind.Option && _resolver is not null && _resolver.TryResolve(instrument, out string optionSymbol))
        {
            return optionSymbol;
        }

        throw new MarketDataException(
            MarketDataFailure.InvalidRequest,
            string.Create(CultureInfo.InvariantCulture, $"No Fyers symbol is known for {instrument.Underlying.Code} {instrument.Kind} {instrument.Strike} {instrument.Right}; options must come from the catalog first."));
    }
}
