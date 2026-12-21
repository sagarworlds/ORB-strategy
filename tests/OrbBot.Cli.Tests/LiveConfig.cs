using System.Net;
using System.Net.Sockets;
using System.Text;

namespace OrbBot.Cli.Tests;

/// <summary>Builds a complete, valid live configuration pointing at a test folder, with fake secrets.</summary>
internal static class LiveConfig
{
    public const string AppSecret = "SECRET-1";
    public const string BotToken = "123:BOT-TOKEN-SECRET";

    public static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static string P(string path) => path.Replace('\\', '/');

    public static string Json(CliHarness h, int port = 5005, string channels = "\"Telegram\", \"Console\"", string mode = "AlertsOnly", string execution = "", string extra = "", bool fyersSecret = true) =>
        $$"""
        {
          "Execution": { "Mode": "{{mode}}", "Lots": 1{{execution}} },
          "Providers": { "MarketData": "Fyers", "Catalog": "Fyers", "Session": "Fyers", "Execution": "{{(mode == "Paper" ? "Paper" : "None")}}" },
          "Notifications": { "Channels": [ {{channels}} ] },
          "Journal": { "Path": "{{P(Path.Combine(h.Root, "data", "journal.db"))}}" },
          "Calendar": { "Path": "{{P(h.CalendarPath)}}" },
          "Safety": { "StopFile": "{{P(Path.Combine(h.Root, "STOP"))}}" },
          "Security": { "KeyDirectory": "{{P(h.Keys)}}", "TokenDirectory": "{{P(h.Tokens)}}" },
          "Login": { "OpenBrowser": false },
          "Fyers": { "AppId": "APP-1", {{(fyersSecret ? "\"SecretKey\": \"" + AppSecret + "\"," : string.Empty)}} "RedirectUri": "http://127.0.0.1:{{port}}/callback" },
          "Telegram": { "BotToken": "{{BotToken}}", "ChatId": "424242" }{{extra}}
        }
        """;
}

/// <summary>Answers Fyers requests by path; records them.</summary>
internal sealed class ScriptedHandler : HttpMessageHandler
{
    private readonly Dictionary<string, (HttpStatusCode Status, string Body)> _routes = [];

    public List<(string Path, string Body)> Requests { get; } = [];

    public ScriptedHandler Route(string path, string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        _routes[path] = (status, body);
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request.RequestUri!.AbsolutePath, body));
        (HttpStatusCode status, string reply) = _routes.TryGetValue(request.RequestUri.AbsolutePath, out var route) ? route : (HttpStatusCode.NotFound, "{}");
        return new HttpResponseMessage(status) { Content = new StringContent(reply, Encoding.UTF8, "application/json") };
    }
}
