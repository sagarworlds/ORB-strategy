using System.Net;
using Microsoft.Extensions.Logging;
using OrbBot.Core.Ports;
using OrbBot.Core.Throttling;

namespace OrbBot.Adapters.Fyers;

/// <summary>
/// The one place that talks HTTP to Fyers for reads: attaches the token, waits for the rate limit, retries transient
/// failures with a growing wait and maps HTTP and body errors to <see cref="MarketDataException"/>. The token travels only in
/// the header and is never logged.
/// </summary>
internal sealed class FyersHttp
{
    private readonly HttpClient _http;
    private readonly FyersOptions _options;
    private readonly IFyersCredentials _credentials;
    private readonly CallThrottle _throttle;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;

    public FyersHttp(HttpClient http, FyersOptions options, IFyersCredentials credentials, CallThrottle throttle, TimeProvider clock, ILogger logger)
    {
        _http = http;
        _options = options;
        _credentials = credentials;
        _throttle = throttle;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Gets a resource and parses it, retrying when the failure is transient.</summary>
    /// <param name="uri">The address.</param>
    /// <param name="what">A short description for the log, such as the symbol and range.</param>
    /// <param name="parse">Turns a 200 body into a result; may throw <see cref="MarketDataException"/>.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<T> GetAsync<T>(Uri uri, string what, Func<string, T> parse, CancellationToken ct)
    {
        MarketDataException? lastFailure = null;
        for (int attempt = 1; attempt <= _options.MaxAttempts; attempt++)
        {
            if (attempt > 1)
            {
                TimeSpan delay = _options.RetryBaseDelay * Math.Pow(2, attempt - 2);
                _logger.LogWarning("Retrying Fyers {What} (attempt {Attempt} of {Max}) after {Delay}: {Reason}", what, attempt, _options.MaxAttempts, delay, lastFailure?.Message);
                await Task.Delay(delay, _clock, ct).ConfigureAwait(false);
            }

            await _throttle.WaitAsync(ct).ConfigureAwait(false);
            _logger.LogInformation("Fyers {What}", what);

            try
            {
                return await SendAsync(uri, parse, ct).ConfigureAwait(false);
            }
            catch (MarketDataException ex) when (ex.Failure is MarketDataFailure.RateLimited or MarketDataFailure.Unavailable)
            {
                lastFailure = ex;
            }
        }

        throw lastFailure!;
    }

    private async Task<T> SendAsync<T>(Uri uri, Func<string, T> parse, CancellationToken ct)
    {
        string? authorization = await _credentials.GetAuthorizationAsync(ct).ConfigureAwait(false);
        if (authorization is null)
        {
            throw new MarketDataException(MarketDataFailure.LoginRequired, "There is no Fyers access token for today; log in to Fyers.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("Authorization", authorization);

        try
        {
            using HttpResponseMessage response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return response.StatusCode switch
            {
                HttpStatusCode.OK => parse(body),
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => throw new MarketDataException(MarketDataFailure.LoginRequired, "Fyers rejected the access token; log in again."),
                HttpStatusCode.TooManyRequests => throw new MarketDataException(MarketDataFailure.RateLimited, "Fyers answered 429 Too Many Requests."),
                >= HttpStatusCode.InternalServerError => throw new MarketDataException(MarketDataFailure.Unavailable, $"Fyers answered HTTP {(int)response.StatusCode}."),
                _ => throw ClientError(response.StatusCode, body),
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

    private static MarketDataException ClientError(HttpStatusCode status, string body)
    {
        // A 4xx body is normally the same error JSON as a 200 with s=error; let the parser classify it.
        try
        {
            using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(body);
            return FyersHistoryParser.FromErrorBody(document.RootElement);
        }
        catch (System.Text.Json.JsonException)
        {
            return new MarketDataException(MarketDataFailure.ProviderError, $"Fyers answered HTTP {(int)status} with an unreadable body.");
        }
    }
}
