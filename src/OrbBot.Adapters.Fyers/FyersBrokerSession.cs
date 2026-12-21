using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Microsoft.Extensions.Logging;
using OrbBot.Core.Ports;
using OrbBot.Core.Time;

namespace OrbBot.Adapters.Fyers;

/// <summary>
/// The daily Fyers login (spec section 4.5). The adapter makes the login link and, when the owner finishes the login in a
/// browser (on this PC through the local listener, or from the phone with <c>/login &lt;url&gt;</c>), exchanges the auth code for
/// today's access token and stores it encrypted. The owner's password never touches the bot. The endpoint paths and field
/// names used here are listed as unverified in <c>docs/adapters/fyers.md</c>.
/// </summary>
public sealed class FyersBrokerSession : IBrokerSession
{
    /// <summary>The provider name used in messages and as the token store key.</summary>
    public const string Name = "Fyers";

    private readonly HttpClient _http;
    private readonly FyersOptions _options;
    private readonly IAccessTokenStore _store;
    private readonly TimeProvider _clock;
    private readonly ILogger<FyersBrokerSession> _logger;
    private string? _state;

    /// <summary>Creates the session.</summary>
    /// <param name="http">The HTTP client.</param>
    /// <param name="options">Options validated with <see cref="FyersOptions.ValidateForLive"/>.</param>
    /// <param name="store">Where today's token is kept, encrypted.</param>
    /// <param name="clock">The clock, to tell today's token from an old one.</param>
    /// <param name="logger">Logger.</param>
    public FyersBrokerSession(HttpClient http, FyersOptions options, IAccessTokenStore store, TimeProvider clock, ILogger<FyersBrokerSession> logger)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);
        _http = http;
        _options = options;
        _store = store;
        _clock = clock;
        _logger = logger;
    }

    /// <inheritdoc />
    public string ProviderName => Name;

    /// <summary>Builds the link the owner opens to log in. The same link is returned until a login completes.</summary>
    /// <returns>The login URL.</returns>
    public Uri BuildLoginUrl()
    {
        _state ??= RandomNumberGenerator.GetHexString(24, lowercase: true);
        string query = $"client_id={Uri.EscapeDataString(_options.AppId)}&redirect_uri={Uri.EscapeDataString(_options.RedirectUri.ToString())}&response_type=code&state={_state}";
        return new Uri(_options.BaseUrl, "/api/v3/generate-authcode?" + query);
    }

    /// <inheritdoc />
    public async Task<SessionStatus> GetStatusAsync(CancellationToken ct)
    {
        StoredToken? token = await _store.GetAsync(Name, ct).ConfigureAwait(false);
        if (token is null || token.IssuedOn != Ist.DateOf(_clock.GetUtcNow()))
        {
            return new SessionNeedsLogin(BuildLoginUrl());
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_options.BaseUrl, "/api/v3/profile"));
        request.Headers.TryAddWithoutValidation("Authorization", $"{_options.AppId}:{token.AccessToken}");
        try
        {
            using HttpResponseMessage response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return FyersSessionStatus.FromResponse(response.StatusCode, body, BuildLoginUrl());
        }
        catch (HttpRequestException ex)
        {
            return new SessionError($"Could not reach Fyers to check the session: {ex.Message}");
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            return new SessionError($"Checking the Fyers session timed out: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<SessionStatus> CompleteLoginAsync(string callbackPayload, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(callbackPayload);
        (string? code, string? problem) = ExtractAuthCode(callbackPayload, _state);
        if (code is null)
        {
            return new SessionError(problem ?? "No login code found.");
        }

        var body = new { grant_type = "authorization_code", appIdHash = AppIdHash(_options.AppId, _options.SecretKey), code };
        try
        {
            using HttpResponseMessage response = await _http.PostAsJsonAsync(new Uri(_options.BaseUrl, "/api/v3/validate-authcode"), body, ct).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            (string? accessToken, string? error) = ReadToken(text);
            if (accessToken is null)
            {
                _logger.LogWarning("Fyers did not accept the login code (HTTP {Status})", (int)response.StatusCode);
                return new SessionError(error ?? $"Fyers answered HTTP {(int)response.StatusCode} to the login code.");
            }

            await _store.SaveAsync(Name, new StoredToken(accessToken, Ist.DateOf(_clock.GetUtcNow())), ct).ConfigureAwait(false);
            _state = null;
            _logger.LogInformation("Fyers login completed; today's token is stored");
            return new SessionReady();
        }
        catch (HttpRequestException ex)
        {
            return new SessionError($"Could not reach Fyers to finish the login: {ex.Message}");
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            return new SessionError($"Finishing the Fyers login timed out: {ex.Message}");
        }
    }

    /// <summary>Finds the auth code in what the owner pasted or the listener caught. Messages never repeat the payload, which is a secret.</summary>
    /// <param name="payload">A redirect URL, or the bare code.</param>
    /// <param name="expectedState">The state in the link this run made; null if none was made (for example after a restart).</param>
    /// <returns>The code, or a problem description.</returns>
    public static (string? Code, string? Problem) ExtractAuthCode(string payload, string? expectedState)
    {
        ArgumentNullException.ThrowIfNull(payload);
        string text = payload.Trim();
        if (text.Length == 0)
        {
            return (null, "Nothing was sent after /login.");
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            return text.Any(char.IsWhiteSpace) ? (null, "That does not look like a redirect URL or a login code.") : (text, null);
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri))
        {
            return (null, "That URL could not be read; copy the whole address from the browser.");
        }

        System.Collections.Specialized.NameValueCollection query = HttpUtility.ParseQueryString(uri.Query);
        string? state = query["state"];
        if (expectedState is not null && state is not null && !string.Equals(state, expectedState, StringComparison.Ordinal))
        {
            return (null, "The login link in that URL was not made by this bot run. Open the newest link and try again.");
        }

        string? code = query["auth_code"] ?? query["code"];
        return string.IsNullOrWhiteSpace(code) ? (null, "That URL has no login code; it may have expired. Open the link again.") : (code, null);
    }

    /// <summary>Computes the app identifier hash Fyers asks for: SHA-256 of <c>appId:secret</c>, in lowercase hex.</summary>
    /// <param name="appId">The app id.</param>
    /// <param name="secretKey">The app secret.</param>
    /// <returns>The hash.</returns>
    public static string AppIdHash(string appId, string secretKey) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{appId}:{secretKey}"))).ToLowerInvariant();

    private static (string? Token, string? Error) ReadToken(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            string status = root.TryGetProperty("s", out JsonElement s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? string.Empty : string.Empty;
            if (status == "ok" && root.TryGetProperty("access_token", out JsonElement token) && token.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(token.GetString()))
            {
                return (token.GetString(), null);
            }

            string message = root.TryGetProperty("message", out JsonElement m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? string.Empty : string.Empty;
            return (null, string.IsNullOrWhiteSpace(message) ? "Fyers did not return a token." : $"Fyers said: {message}");
        }
        catch (JsonException)
        {
            return (null, "Fyers answered with something that is not JSON.");
        }
    }
}
