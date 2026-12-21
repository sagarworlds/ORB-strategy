using System.Globalization;
using Microsoft.Extensions.Logging;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Throttling;
using OrbBot.Core.Time;

namespace OrbBot.Adapters.Fyers;

/// <summary>
/// Historical candles from Fyers over plain REST. It owns symbol mapping, request chunking, rate limiting and
/// retries, so callers see only the canonical <see cref="ICandleSource"/>. The access token is sent in a header and is
/// never logged.
/// </summary>
public sealed class FyersHistoryClient : ICandleSource
{
    private readonly FyersOptions _options;
    private readonly FyersHttp _http;

    /// <summary>Creates the client with the token given in the options (command-line tools).</summary>
    /// <param name="http">The HTTP client; tests pass one backed by recorded responses.</param>
    /// <param name="options">Validated options.</param>
    /// <param name="throttle">Enforces the call limits; share one instance across all Fyers calls.</param>
    /// <param name="clock">The clock, used for retry waits.</param>
    /// <param name="logger">Logger.</param>
    public FyersHistoryClient(HttpClient http, FyersOptions options, CallThrottle throttle, TimeProvider clock, ILogger<FyersHistoryClient> logger)
        : this(http, options, new StaticFyersCredentials(options ?? throw new ArgumentNullException(nameof(options))), throttle, clock, logger)
    {
    }

    /// <summary>Creates the client with credentials from any source, such as today's stored login token.</summary>
    /// <param name="http">The HTTP client.</param>
    /// <param name="options">Validated options.</param>
    /// <param name="credentials">Supplies the <c>Authorization</c> header value.</param>
    /// <param name="throttle">Enforces the call limits; share one instance across all Fyers calls.</param>
    /// <param name="clock">The clock, used for retry waits.</param>
    /// <param name="logger">Logger.</param>
    public FyersHistoryClient(HttpClient http, FyersOptions options, IFyersCredentials credentials, CallThrottle throttle, TimeProvider clock, ILogger<FyersHistoryClient> logger)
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
    public async Task<IReadOnlyList<Candle>> GetCandlesAsync(
        InstrumentRef instrument,
        CandleInterval interval,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        if (!FyersSymbolMapper.TryToFyers(instrument, out string symbol))
        {
            throw new MarketDataException(MarketDataFailure.InvalidRequest, $"The Fyers adapter cannot map {instrument.Underlying.Code} ({instrument.Kind}) to a Fyers symbol.");
        }

        if (toExclusive <= fromInclusive)
        {
            return [];
        }

        DateOnly firstDay = Ist.DateOf(fromInclusive);
        DateOnly lastDay = Ist.DateOf(toExclusive - TimeSpan.FromTicks(1));
        var candles = new List<Candle>();

        // One request may cover only so many days; walk the range in chunks.
        for (DateOnly chunkStart = firstDay; chunkStart <= lastDay; chunkStart = chunkStart.AddDays(_options.MaxDaysPerRequest))
        {
            DateOnly chunkEnd = chunkStart.AddDays(_options.MaxDaysPerRequest - 1) < lastDay ? chunkStart.AddDays(_options.MaxDaysPerRequest - 1) : lastDay;
            IReadOnlyList<Candle> chunk = await FetchChunkAsync(instrument, interval, symbol, chunkStart, chunkEnd, ct).ConfigureAwait(false);
            candles.AddRange(chunk.Where(c => c.Start >= fromInclusive && c.Start < toExclusive));
        }

        return Distinct(candles, symbol);
    }

    private Task<IReadOnlyList<Candle>> FetchChunkAsync(
        InstrumentRef instrument, CandleInterval interval, string symbol, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var uri = new Uri(_options.BaseUrl, string.Create(
            CultureInfo.InvariantCulture,
            $"/data/history?symbol={Uri.EscapeDataString(symbol)}&resolution={FyersSymbolMapper.Resolution(interval)}&date_format=1&range_from={from:yyyy-MM-dd}&range_to={to:yyyy-MM-dd}"));

        string what = string.Create(CultureInfo.InvariantCulture, $"history {symbol} {FyersSymbolMapper.Resolution(interval)} {from:yyyy-MM-dd}..{to:yyyy-MM-dd}");
        return _http.GetAsync(uri, what, body => FyersHistoryParser.Parse(body, instrument, interval), ct);
    }

    private static List<Candle> Distinct(List<Candle> candles, string symbol)
    {
        var ordered = candles.OrderBy(c => c.Start).ToList();
        var result = new List<Candle>(ordered.Count);
        foreach (Candle candle in ordered)
        {
            if (result.Count > 0 && result[^1].Start == candle.Start)
            {
                // Overlapping chunks may repeat a candle; identical repeats are harmless, conflicting ones are not.
                if (result[^1] != candle)
                {
                    throw new MarketDataException(MarketDataFailure.DataCorrupt, $"Fyers returned two different candles for {symbol} at {Ist.ToIst(candle.Start):yyyy-MM-dd HH:mm}.");
                }

                continue;
            }

            result.Add(candle);
        }

        return result;
    }
}
