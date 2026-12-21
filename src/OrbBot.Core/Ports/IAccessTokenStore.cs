namespace OrbBot.Core.Ports;

/// <summary>A broker access token and the day it was issued. Printing it never shows the token.</summary>
public sealed class StoredToken
{
    /// <summary>Creates a stored token.</summary>
    /// <param name="accessToken">The token.</param>
    /// <param name="issuedOn">The IST date it was issued.</param>
    public StoredToken(string accessToken, DateOnly issuedOn)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);
        AccessToken = accessToken;
        IssuedOn = issuedOn;
    }

    /// <summary>Gets the token. A secret: never log it.</summary>
    public string AccessToken { get; }

    /// <summary>Gets the IST date it was issued.</summary>
    public DateOnly IssuedOn { get; }

    /// <inheritdoc />
    public override string ToString() => $"StoredToken(IssuedOn={IssuedOn:yyyy-MM-dd}, AccessToken=redacted)";
}

/// <summary>Keeps the day's broker token between runs, encrypted. Implementations never write it in plain text.</summary>
public interface IAccessTokenStore
{
    /// <summary>Reads the stored token for a provider.</summary>
    /// <param name="provider">The provider name.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The token, or null when none is stored or it cannot be read.</returns>
    Task<StoredToken?> GetAsync(string provider, CancellationToken ct);

    /// <summary>Stores a token, replacing any earlier one.</summary>
    /// <param name="provider">The provider name.</param>
    /// <param name="token">The token.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that completes when the token is stored.</returns>
    Task SaveAsync(string provider, StoredToken token, CancellationToken ct);
}
