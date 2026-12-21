using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging;

namespace OrbBot.Infrastructure.Security;

/// <summary>
/// Catches the browser's redirect after the owner logs in to the broker, on 127.0.0.1 only (spec section 4.5, the on-the-PC
/// way). It reads one request line, hands the address to the caller and tells the owner they can close the tab. The address
/// holds a one-time login code, so it is never logged. Nothing is reachable from other machines: the socket is bound to
/// the loopback interface.
/// </summary>
public sealed class LoginCallbackListener : IDisposable
{
    private const int MaxRequestBytes = 8192;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    private readonly Uri _redirectUri;
    private readonly ILogger<LoginCallbackListener> _logger;
    private TcpListener? _listener;

    /// <summary>Creates the listener.</summary>
    /// <param name="redirectUri">The registered redirect address; its port and path are what the listener answers on.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="ArgumentException">The address is not a loopback http address.</exception>
    public LoginCallbackListener(Uri redirectUri, ILogger<LoginCallbackListener> logger)
    {
        ArgumentNullException.ThrowIfNull(redirectUri);
        ArgumentNullException.ThrowIfNull(logger);
        if (redirectUri.Scheme != Uri.UriSchemeHttp || !redirectUri.IsLoopback)
        {
            throw new ArgumentException("The redirect address must be an http address on this machine, such as http://127.0.0.1:5005/callback.", nameof(redirectUri));
        }

        _redirectUri = redirectUri;
        _logger = logger;
    }

    /// <summary>Gets the port being listened on; available after <see cref="Start"/>.</summary>
    public int Port => ((IPEndPoint)(_listener ?? throw new InvalidOperationException("Call Start first.")).LocalEndpoint).Port;

    /// <summary>Starts listening, so the port is bound before the login link is shown.</summary>
    /// <exception cref="IOException">The port is in use.</exception>
    public void Start()
    {
        if (_listener is not null)
        {
            return;
        }

        var listener = new TcpListener(IPAddress.Loopback, _redirectUri.Port);
        try
        {
            listener.Start();
        }
        catch (SocketException ex)
        {
            throw new IOException($"Cannot listen on 127.0.0.1:{_redirectUri.Port} for the login: {ex.Message}. Another program may be using that port; change Fyers:RedirectUri here and in the Fyers app settings.", ex);
        }

        _listener = listener;
    }

    /// <summary>Yields the address of each valid callback until cancelled.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The full callback addresses, each holding the one-time code. A secret: do not log it.</returns>
    public async IAsyncEnumerable<string> ListenAsync([EnumeratorCancellation] CancellationToken ct)
    {
        Start();
        TcpListener listener = _listener!;
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }

            using (client)
            {
                string? callback = await HandleAsync(client, ct).ConfigureAwait(false);
                if (callback is not null)
                {
                    yield return callback;
                }
            }
        }
    }

    /// <inheritdoc />
    public void Dispose() => _listener?.Stop();

    private async Task<string?> HandleAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ReadTimeout);
            NetworkStream stream = client.GetStream();

            string? requestLine = await ReadRequestLineAsync(stream, timeout.Token).ConfigureAwait(false);
            string[] parts = (requestLine ?? string.Empty).Split(' ');
            bool valid = parts.Length >= 2
                && parts[0] == "GET"
                && Uri.TryCreate(new Uri($"http://127.0.0.1:{Port}"), parts[1], out Uri? target)
                && string.Equals(target.AbsolutePath, _redirectUri.AbsolutePath, StringComparison.Ordinal);

            await RespondAsync(stream, valid, timeout.Token).ConfigureAwait(false);
            return valid ? new Uri(new Uri($"http://127.0.0.1:{Port}"), parts[1]).ToString() : null;
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            _logger.LogWarning("A connection to the login listener was dropped: {Reason}", ex.GetType().Name);
            return null;
        }
    }

    private static async Task<string?> ReadRequestLineAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxRequestBytes];
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            int lineEnd = Array.IndexOf(buffer, (byte)'\n', 0, total);
            if (lineEnd >= 0)
            {
                return Encoding.ASCII.GetString(buffer, 0, lineEnd).TrimEnd('\r');
            }
        }

        return null;
    }

    private static async Task RespondAsync(NetworkStream stream, bool accepted, CancellationToken ct)
    {
        string body = accepted
            ? "<html><body><h3>Login received.</h3><p>You can close this tab and go back to the bot.</p></body></html>"
            : "<html><body>Not found.</body></html>";
        string response = $"HTTP/1.1 {(accepted ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";
        await stream.WriteAsync(Encoding.UTF8.GetBytes(response), ct).ConfigureAwait(false);
    }
}
