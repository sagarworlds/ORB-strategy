using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using OrbBot.Infrastructure.Security;

namespace OrbBot.Infrastructure.Tests;

/// <summary>The local listener that catches the broker's redirect (spec section 4.5): loopback only, one request line, nothing logged.</summary>
public sealed class LoginListenerTests
{
    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static LoginCallbackListener Create(int port) =>
        new(new Uri($"http://127.0.0.1:{port}/callback"), NullLogger<LoginCallbackListener>.Instance);

    private static async Task<string> Request(int port, string raw)
    {
        // A listener that stops answering must fail the test, not hang it.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
        NetworkStream stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(raw), timeout.Token);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync(timeout.Token);
    }

    private static async Task<string?> FirstAsync(LoginCallbackListener listener, CancellationToken ct)
    {
        await foreach (string callback in listener.ListenAsync(ct))
        {
            return callback;
        }

        return null;
    }

    [Fact]
    public async Task A_redirect_to_the_registered_path_is_handed_over_and_the_owner_is_told_to_close_the_tab()
    {
        int port = FreePort();
        using LoginCallbackListener listener = Create(port);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Task<string?> first = FirstAsync(listener, timeout.Token);

        string response = await Request(port, "GET /callback?s=ok&auth_code=THE-CODE&state=abc HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n");

        Assert.Equal($"http://127.0.0.1:{port}/callback?s=ok&auth_code=THE-CODE&state=abc", await first);
        Assert.StartsWith("HTTP/1.1 200 OK", response, StringComparison.Ordinal);
        Assert.Contains("You can close this tab", response, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_request_to_any_other_path_is_refused_and_not_handed_over()
    {
        int port = FreePort();
        using LoginCallbackListener listener = Create(port);
        listener.Start();
        using var cancel = new CancellationTokenSource();
        Task<string?> first = FirstAsync(listener, cancel.Token);

        string wrongPath = await Request(port, "GET /admin?auth_code=X HTTP/1.1\r\n\r\n");
        string wrongMethod = await Request(port, "POST /callback?auth_code=X HTTP/1.1\r\n\r\n");
        string garbage = await Request(port, "not http at all\r\n");

        Assert.StartsWith("HTTP/1.1 404", wrongPath, StringComparison.Ordinal);
        Assert.StartsWith("HTTP/1.1 404", wrongMethod, StringComparison.Ordinal);
        Assert.StartsWith("HTTP/1.1 404", garbage, StringComparison.Ordinal);
        Assert.False(first.IsCompleted);

        await Request(port, "GET /callback?auth_code=REAL HTTP/1.1\r\n\r\n");
        Assert.EndsWith("auth_code=REAL", (await first)!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Several_logins_in_a_row_each_come_through()
    {
        int port = FreePort();
        using LoginCallbackListener listener = Create(port);
        listener.Start();
        using var cancel = new CancellationTokenSource();
        var received = new List<string>();
        Task reading = Task.Run(async () =>
        {
            await foreach (string callback in listener.ListenAsync(cancel.Token))
            {
                received.Add(callback);
                if (received.Count == 2)
                {
                    await cancel.CancelAsync();
                }
            }
        });

        await Request(port, "GET /callback?auth_code=ONE HTTP/1.1\r\n\r\n");
        await Request(port, "GET /callback?auth_code=TWO HTTP/1.1\r\n\r\n");
        await reading.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(2, received.Count);
    }

    [Fact]
    public async Task Cancelling_ends_the_listening_without_an_error()
    {
        int port = FreePort();
        using LoginCallbackListener listener = Create(port);
        using var cancel = new CancellationTokenSource();
        Task<string?> first = FirstAsync(listener, cancel.Token);

        await cancel.CancelAsync();

        Assert.Null(await first.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void It_listens_on_the_loopback_interface_only()
    {
        int port = FreePort();
        using LoginCallbackListener listener = Create(port);
        listener.Start();

        Assert.Equal(port, listener.Port);
        Assert.Contains(IPAddress.Loopback.ToString(), System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(l => l.Port == port).Select(l => l.Address.ToString()));
        Assert.DoesNotContain(IPAddress.Any.ToString(), System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(l => l.Port == port).Select(l => l.Address.ToString()));
    }

    [Fact]
    public void A_port_already_in_use_is_reported_with_what_to_change()
    {
        var occupant = new TcpListener(IPAddress.Loopback, 0);
        occupant.Start();
        try
        {
            int port = ((IPEndPoint)occupant.LocalEndpoint).Port;
            using LoginCallbackListener listener = Create(port);

            IOException ex = Assert.Throws<IOException>(listener.Start);

            Assert.Contains("Fyers:RedirectUri", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            occupant.Stop();
        }
    }

    [Theory]
    [InlineData("https://127.0.0.1:5005/callback")]
    [InlineData("http://example.com:5005/callback")]
    public void A_redirect_that_is_not_plain_http_on_this_machine_is_refused(string uri)
    {
        Assert.Throws<ArgumentException>(() => new LoginCallbackListener(new Uri(uri), NullLogger<LoginCallbackListener>.Instance));
    }

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://example.com/x")]
    [InlineData("javascript:alert(1)")]
    public void Only_web_addresses_are_ever_opened_in_a_browser(string uri)
    {
        Assert.False(BrowserLauncher.TryOpen(new Uri(uri)));
    }
}
