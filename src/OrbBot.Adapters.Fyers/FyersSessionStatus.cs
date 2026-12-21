using System.Net;
using System.Text.Json;
using OrbBot.Core.Ports;

namespace OrbBot.Adapters.Fyers;

/// <summary>Turns a Fyers profile-check response into the canonical <see cref="SessionStatus"/>.</summary>
public static class FyersSessionStatus
{
    /// <summary>Maps a response.</summary>
    /// <param name="statusCode">The HTTP status.</param>
    /// <param name="body">The response body.</param>
    /// <param name="loginUrl">Where the owner logs in; returned when a login is needed.</param>
    /// <returns>
    /// <see cref="SessionReady"/> for a good response; <see cref="SessionNeedsLogin"/> when the token is missing,
    /// invalid or expired; otherwise <see cref="SessionError"/> with a message for the alert.
    /// </returns>
    public static SessionStatus FromResponse(HttpStatusCode statusCode, string body, Uri loginUrl)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(loginUrl);

        if (statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return new SessionNeedsLogin(loginUrl);
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            string status = root.TryGetProperty("s", out JsonElement s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? string.Empty : string.Empty;

            if (statusCode == HttpStatusCode.OK && status == "ok")
            {
                return new SessionReady();
            }

            MarketDataException error = FyersHistoryParser.FromErrorBody(root);
            return error.Failure == MarketDataFailure.LoginRequired
                ? new SessionNeedsLogin(loginUrl)
                : new SessionError(error.Message);
        }
        catch (JsonException)
        {
            return new SessionError($"Fyers answered HTTP {(int)statusCode} with a response that is not JSON.");
        }
    }
}
