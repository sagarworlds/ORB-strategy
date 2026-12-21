using System.Globalization;
using System.Net;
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
    private readonly HttpClient _http;
    private readonly FyersOptions _options;
    private readonly CallThrottle _throttle;
    private readonly TimeProvider _clock;
    private readonly ILogger<FyersHistoryClient> _logger;

    /// <summary>Creates the client.</summary>
    /// <param name="http">The HTTP client; tests pass one backed by recorded responses.</param>
    /// <param name="options">Validated options.</param>
    /// <param name="throttle">Enforces the call limits; share one instance across all Fyers calls.</param>
    /// <param name="clock">The clock, used for retry waits.</param>
    /// <param name="logger">Logger.</param>
    public FyersHistoryClient(HttpClient http, FyersOptions options, CallThrottle throttle, TimeProvider clock, ILogger<FyersHistoryClient> logger)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(throttle);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);
        _http = http;
        _options = options;
        _throttle = throttle;
        _clock = clock;
        _logger = logger;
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

    private async Task<IReadOnlyList<Candle>> FetchChunkAsync(
        InstrumentRef instrument, CandleInterval interval, string symbol, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var uri = new Uri(_options.BaseUrl, string.Create(
            CultureInfo.InvariantCulture,
            $"/data/history?symbol={Uri.EscapeDataString(symbol)}&resolution={FyersSymbolMapper.Resolution(interval)}&date_format=1&range_from={from:yyyy-MM-dd}&range_to={to:yyyy-MM-dd}"));

        MarketDataException? lastFailure = null;
        for (int attempt = 1; attempt <= _options.MaxAttempts; attempt++)
        {
            if (attempt > 1)
            {
                TimeSpan delay = _options.RetryBaseDelay * Math.Pow(2, attempt - 2);
                _logger.LogWarning("Retrying Fyers history {Symbol} {From}..{To} (attempt {Attempt} of {Max}) after {Delay}: {Reason}", symbol, from, to, attempt, _options.MaxAttempts, delay, lastFailure?.Message);
                await Task.Delay(delay, _clock, ct).ConfigureAwait(false);
            }

            await _throttle.WaitAsync(ct).ConfigureAwait(false);
            _logger.LogInformation("Fyers history {Symbol} {Resolution} {From}..{To}", symbol, FyersSymbolMapper.Resolution(interval), from, to);

            try
            {
                return await SendAsync(uri, instrument, interval, ct).ConfigureAwait(false);
            }
            catch (MarketDataException ex) when (IsTransient(ex.Failure))
            {
                lastFailure = ex;
            }
        }

        throw lastFailure!;
    }

    private async Task<IReadOnlyList<Candle>> SendAsync(Uri uri, InstrumentRef instrument, CandleInterval interval, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);

        // The token travels only in this header. It is never written to a log or an exception message.
        request.Headers.TryAddWithoutValidation("Authorization", $"{_options.AppId}:{_options.AccessToken}");

        try
        {
            using HttpResponseMessage response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return response.StatusCode switch
            {
                HttpStatusCode.OK => FyersHistoryParser.Parse(body, instrument, interval),
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => throw new MarketDataException(MarketDataFailure.LoginRequired, "Fyers rejected the access token; log in again and update Fyers:AccessToken."),
                HttpStatusCode.TooManyRequests => throw new MarketDataException(MarketDataFailure.RateLimited, "Fyers answered 429 Too Many Requests."),
                >= HttpStatusCode.InternalServerError => throw new MarketDataException(MarketDataFailure.Unavailable, $"Fyers answered HTTP {(int)response.StatusCode}."),
                _ => FromClientError(response.StatusCode, body),
            };
        }
        catch (HttpRequestException ex)
        {
            throw new MarketDataException(MarketDataFailure.Unavailable, $"Could not reach Fyers: {ex.Message}", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new MarketDataException(MarketDataFailure.Unavailable, "The Fyers request timed out.", ex);
        }
    }

    private static IReadOnlyList<Candle> FromClientError(HttpStatusCode status, string body)
    {
        // A 4xx body is normally the same error JSON as a 200 with s=error; let the parser classify it.
        try
        {
            using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(body);
            throw FyersHistoryParser.FromErrorBody(document.RootElement);
        }
        catch (System.Text.Json.JsonException)
        {
            throw new MarketDataException(MarketDataFailure.ProviderError, $"Fyers answered HTTP {(int)status} with an unreadable body.");
        }
    }

    private static bool IsTransient(MarketDataFailure failure) =>
        failure is MarketDataFailure.RateLimited or MarketDataFailure.Unavailable;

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
