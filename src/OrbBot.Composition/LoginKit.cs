using Microsoft.Extensions.Logging;
using OrbBot.Adapters.Fyers;
using OrbBot.Core.Ports;
using OrbBot.Infrastructure.Security;

namespace OrbBot.Composition;

/// <summary>Just what <c>orbbot login</c> needs: the broker session, the token store and the local listener. It needs no calendar, journal or Telegram.</summary>
public sealed class LoginKit : IDisposable
{
    private readonly HttpClient _http;

    private LoginKit(IBrokerSession session, LoginCallbackListener listener, IAccessTokenStore tokens, HttpClient http)
    {
        Session = session;
        Listener = listener;
        Tokens = tokens;
        _http = http;
    }

    /// <summary>Gets the broker session.</summary>
    public IBrokerSession Session { get; }

    /// <summary>Gets the listener that catches the browser's redirect on this PC.</summary>
    public LoginCallbackListener Listener { get; }

    /// <summary>Gets the encrypted token store.</summary>
    public IAccessTokenStore Tokens { get; }

    /// <summary>Builds the kit.</summary>
    /// <param name="fyers">Fyers options validated with <see cref="FyersOptions.ValidateForLive"/>.</param>
    /// <param name="keyDirectory">Where the key ring is kept.</param>
    /// <param name="tokenDirectory">Where encrypted tokens are kept.</param>
    /// <param name="logs">Logger factory.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="overrides">Replacements for the network, for tests.</param>
    /// <returns>The kit.</returns>
    public static LoginKit Create(FyersOptions fyers, string keyDirectory, string tokenDirectory, ILoggerFactory logs, TimeProvider clock, CompositionOverrides? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(fyers);
        ArgumentNullException.ThrowIfNull(logs);
        ArgumentNullException.ThrowIfNull(clock);
        var http = overrides?.HttpHandler is { } handler ? new HttpClient(handler, disposeHandler: false) : new HttpClient();
        var tokens = new DataProtectionTokenStore(keyDirectory, tokenDirectory, logs.CreateLogger<DataProtectionTokenStore>());
        return new LoginKit(
            new FyersBrokerSession(http, fyers, tokens, clock, logs.CreateLogger<FyersBrokerSession>()),
            new LoginCallbackListener(fyers.RedirectUri, logs.CreateLogger<LoginCallbackListener>()),
            tokens,
            http);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Listener.Dispose();
        _http.Dispose();
    }
}
