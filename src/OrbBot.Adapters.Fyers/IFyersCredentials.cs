using OrbBot.Core.Ports;
using OrbBot.Core.Time;

namespace OrbBot.Adapters.Fyers;

/// <summary>Supplies the value for the <c>Authorization</c> header. Where the token comes from is the implementation's business.</summary>
public interface IFyersCredentials
{
    /// <summary>Gets the header value.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The value (<c>appId:accessToken</c>), or null when there is no usable token and the owner must log in.</returns>
    Task<string?> GetAuthorizationAsync(CancellationToken ct);
}

/// <summary>A token given in the options: used by the command-line tools, where the owner pastes today's token.</summary>
public sealed class StaticFyersCredentials : IFyersCredentials
{
    private readonly FyersOptions _options;

    /// <summary>Creates the credentials.</summary>
    /// <param name="options">The options holding the app id and token.</param>
    public StaticFyersCredentials(FyersOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    /// <inheritdoc />
    public Task<string?> GetAuthorizationAsync(CancellationToken ct) =>
        Task.FromResult<string?>(string.IsNullOrWhiteSpace(_options.AccessToken) ? null : $"{_options.AppId}:{_options.AccessToken}");
}

/// <summary>Today's token from the encrypted token store, written by the login flow. A token from an earlier day is not used.</summary>
public sealed class StoredFyersCredentials : IFyersCredentials
{
    private readonly FyersOptions _options;
    private readonly IAccessTokenStore _store;
    private readonly TimeProvider _clock;

    /// <summary>Creates the credentials.</summary>
    /// <param name="options">The options holding the app id.</param>
    /// <param name="store">The token store.</param>
    /// <param name="clock">The clock, to tell today's token from an old one.</param>
    public StoredFyersCredentials(FyersOptions options, IAccessTokenStore store, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clock);
        _options = options;
        _store = store;
        _clock = clock;
    }

    /// <inheritdoc />
    public async Task<string?> GetAuthorizationAsync(CancellationToken ct)
    {
        StoredToken? token = await _store.GetAsync(FyersBrokerSession.Name, ct).ConfigureAwait(false);
        return token is not null && token.IssuedOn == Ist.DateOf(_clock.GetUtcNow())
            ? $"{_options.AppId}:{token.AccessToken}"
            : null;
    }
}
