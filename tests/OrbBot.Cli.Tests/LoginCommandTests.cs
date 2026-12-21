using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using OrbBot.Core.Ports;
using OrbBot.Infrastructure.Security;

namespace OrbBot.Cli.Tests;

/// <summary>`orbbot login`: the daily login from the PC, by pasting the redirect or by catching it on 127.0.0.1.</summary>
public sealed class LoginCommandTests : IDisposable
{
    private const string IssuedToken = "tok-ISSUED-1234567890";
    private const string AuthCode = "ULTRA-SECRET-AUTH-CODE";
    private readonly CliHarness _h = new();

    public void Dispose() => _h.Dispose();

    private static ScriptedHandler Fyers() =>
        new ScriptedHandler()
            .Route("/api/v3/validate-authcode", $$"""{"s":"ok","code":200,"access_token":"{{IssuedToken}}"}""")
            .Route("/api/v3/profile", """{"s":"ok","code":200}""");

    private DataProtectionTokenStore Store() => new(_h.Keys, _h.Tokens, NullLogger<DataProtectionTokenStore>.Instance);

    private void Configure(int port = 5005, bool withSecret = true)
    {
        _h.WriteFullCalendar();
        _h.WriteConfig(LiveConfig.Json(_h, port, fyersSecret: withSecret));
    }

    private string[] Login(params string[] extra) => ["login", "--config", _h.ConfigPath, "--log-dir", _h.Logs, "--no-browser", .. extra];

    [Fact]
    public async Task Pasting_the_redirect_url_logs_in_and_stores_todays_token_encrypted()
    {
        Configure();
        var input = new StringReader($"http://127.0.0.1:5005/callback?s=ok&auth_code={AuthCode}\n");

        (int code, string output, string error) = await _h.RunAsync(Login("--paste"), Fyers(), input);

        Assert.True(code == 0, error);
        Assert.Contains("login done", output, StringComparison.Ordinal);
        StoredToken stored = (await Store().GetAsync("Fyers", CancellationToken.None))!;
        Assert.Equal(IssuedToken, stored.AccessToken);
        Assert.Equal(new DateOnly(2026, 12, 23), stored.IssuedOn);
        foreach (string file in Directory.GetFiles(_h.Tokens))
        {
            Assert.DoesNotContain(IssuedToken, await File.ReadAllTextAsync(file), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_login_link_is_printed_and_the_secrets_codes_and_tokens_never_are()
    {
        Configure();
        var input = new StringReader($"http://127.0.0.1:5005/callback?auth_code={AuthCode}\n");

        (_, string output, string error) = await _h.RunAsync(Login("--paste"), Fyers(), input);

        Assert.Contains("generate-authcode?client_id=APP-1", output, StringComparison.Ordinal);
        foreach (string secret in new[] { LiveConfig.AppSecret, AuthCode, IssuedToken })
        {
            Assert.DoesNotContain(secret, output + error, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Catching_the_redirect_on_this_PC_logs_in_without_pasting()
    {
        int port = LiveConfig.FreePort();
        Configure(port);
        var output = new StringWriter();
        var error = new StringWriter();
        Task<int> login = CliApp.RunAsync(Login(), new CliEnvironment(output, error, _h.Clock, Fyers()), CancellationToken.None);

        await WaitForText(output, "generate-authcode");
        string loginLine = output.ToString().Split('\n').First(l => l.Contains("generate-authcode", StringComparison.Ordinal));
        string state = System.Web.HttpUtility.ParseQueryString(new Uri(loginLine.Trim()).Query)["state"]!;
        await BrowserRedirect(port, $"/callback?s=ok&code=200&auth_code={AuthCode}&state={state}");

        Assert.Equal(0, await login.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal(IssuedToken, (await Store().GetAsync("Fyers", CancellationToken.None))!.AccessToken);
        Assert.DoesNotContain(AuthCode, output.ToString() + error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_login_that_never_arrives_gives_up_after_the_wait_and_says_to_try_again()
    {
        int port = LiveConfig.FreePort();
        Configure(port);
        var output = new StringWriter();
        var error = new StringWriter();
        Task<int> login = CliApp.RunAsync(Login("--wait-minutes", "2"), new CliEnvironment(output, error, _h.Clock, Fyers()), CancellationToken.None);

        await WaitForText(output, "generate-authcode");
        _h.Clock.Advance(TimeSpan.FromMinutes(3));

        Assert.Equal(1, await login.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Contains("No login was received", error.ToString(), StringComparison.Ordinal);
        Assert.Null(await Store().GetAsync("Fyers", CancellationToken.None));
    }

    [Fact]
    public async Task When_the_port_is_taken_it_says_to_use_paste_instead()
    {
        var occupant = new TcpListener(IPAddress.Loopback, 0);
        occupant.Start();
        try
        {
            Configure(((IPEndPoint)occupant.LocalEndpoint).Port);

            (int code, _, string error) = await _h.RunAsync(Login(), Fyers());

            Assert.Equal(1, code);
            Assert.Contains("orbbot login --paste", error, StringComparison.Ordinal);
        }
        finally
        {
            occupant.Stop();
        }
    }

    [Fact]
    public async Task When_already_logged_in_for_today_nothing_more_is_asked()
    {
        Configure();
        await Store().SaveAsync("Fyers", new StoredToken(IssuedToken, new DateOnly(2026, 12, 23)), CancellationToken.None);

        (int code, string output, _) = await _h.RunAsync(Login(), Fyers());

        Assert.Equal(0, code);
        Assert.Contains("Already logged in to Fyers for today", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_code_Fyers_refuses_is_reported_and_nothing_is_stored()
    {
        Configure();
        ScriptedHandler fyers = new ScriptedHandler().Route("/api/v3/validate-authcode", """{"s":"error","code":-501,"message":"auth code expired"}""", HttpStatusCode.BadRequest);

        (int code, _, string error) = await _h.RunAsync(Login("--paste"), fyers, new StringReader("http://127.0.0.1:5005/callback?auth_code=OLD\n"));

        Assert.Equal(1, code);
        Assert.Contains("auth code expired", error, StringComparison.Ordinal);
        Assert.Null(await Store().GetAsync("Fyers", CancellationToken.None));
    }

    [Fact]
    public async Task Pasting_nothing_is_reported()
    {
        Configure();

        (int code, _, string error) = await _h.RunAsync(Login("--paste"), Fyers(), new StringReader("\n"));

        Assert.Equal(1, code);
        Assert.Contains("No login was received", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_url_from_some_other_login_link_is_refused()
    {
        Configure();

        (int code, _, string error) = await _h.RunAsync(Login("--paste"), Fyers(), new StringReader("http://127.0.0.1:5005/callback?auth_code=X&state=somebody-elses\n"));

        Assert.Equal(1, code);
        Assert.Contains("not made by this bot run", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_login_settings_are_reported_before_anything_is_tried()
    {
        Configure(withSecret: false);

        (int code, _, string error) = await _h.RunAsync(Login("--paste"), Fyers(), new StringReader("x\n"));

        Assert.Equal(2, code);
        Assert.Contains("Fyers:SecretKey is missing", error, StringComparison.Ordinal);
    }

    private static async Task WaitForText(StringWriter writer, string text)
    {
        for (int i = 0; i < 400 && !writer.ToString().Contains(text, StringComparison.Ordinal); i++)
        {
            await Task.Delay(25);
        }

        Assert.Contains(text, writer.ToString(), StringComparison.Ordinal);
    }

    private static async Task BrowserRedirect(int port, string pathAndQuery)
    {
        // The listener starts just before the link is printed, but retry briefly in case of a slow machine.
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port);
                NetworkStream stream = client.GetStream();
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET {pathAndQuery} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"));
                using var reader = new StreamReader(stream);
                await reader.ReadToEndAsync();
                return;
            }
            catch (SocketException) when (attempt < 40)
            {
                await Task.Delay(25);
            }
        }
    }
}
