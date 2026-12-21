namespace OrbBot.Core.Ports;

/// <summary>Daily broker login state. The login itself is always a manual 2FA step done by the owner; passwords are never stored.</summary>
public interface IBrokerSession
{
    /// <summary>Gets the provider's display name for messages, such as <c>Fyers</c>.</summary>
    string ProviderName { get; }

    /// <summary>Checks whether today's session is usable.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Ready, a login link, or an error to alert on.</returns>
    Task<SessionStatus> GetStatusAsync(CancellationToken ct);

    /// <summary>Finishes a login from what the broker's page redirected to.</summary>
    /// <param name="callbackPayload">The redirect URL, an auth code or a token, as the owner pasted or the local listener caught it.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The session status after the attempt.</returns>
    Task<SessionStatus> CompleteLoginAsync(string callbackPayload, CancellationToken ct);
}
