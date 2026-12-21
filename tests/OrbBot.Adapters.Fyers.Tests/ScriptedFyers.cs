using System.Net;
using System.Text;
using OrbBot.Core.Ports;

namespace OrbBot.Adapters.Fyers.Tests;

/// <summary>One request the scripted Fyers saw.</summary>
internal sealed record Seen(HttpMethod Method, Uri Uri, string? Authorization, string Body);

/// <summary>Answers requests by path from a script and records them. No network.</summary>
internal sealed class ScriptedFyers : HttpMessageHandler
{
    private readonly Dictionary<string, Func<Uri, HttpResponseMessage>> _routes = new(StringComparer.Ordinal);

    public List<Seen> Requests { get; } = [];

    public ScriptedFyers Route(string path, string body, HttpStatusCode status = HttpStatusCode.OK) =>
        Route(path, _ => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

    public ScriptedFyers Route(string path, Func<Uri, HttpResponseMessage> respond)
    {
        _routes[path] = respond;
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add(new Seen(request.Method, request.RequestUri!, request.Headers.TryGetValues("Authorization", out IEnumerable<string>? v) ? v.Single() : null, body));

        return _routes.TryGetValue(request.RequestUri!.AbsolutePath, out Func<Uri, HttpResponseMessage>? respond)
            ? respond(request.RequestUri)
            : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") };
    }
}

internal sealed class InMemoryTokenStore : IAccessTokenStore
{
    public Dictionary<string, StoredToken> Tokens { get; } = [];

    public Task<StoredToken?> GetAsync(string provider, CancellationToken ct) => Task.FromResult(Tokens.GetValueOrDefault(provider));

    public Task SaveAsync(string provider, StoredToken token, CancellationToken ct)
    {
        Tokens[provider] = token;
        return Task.CompletedTask;
    }
}

/// <summary>Sample responses shaped like the Fyers APIs as remembered; hand-built, not recorded (see docs/adapters/fyers.md).</summary>
internal static class LiveFixtures
{
    public const string ProfileOk = """{"s":"ok","code":200,"message":"","data":{"name":"Test User"}}""";

    public const string TokenOk = """{"s":"ok","code":200,"message":"","access_token":"tok-ISSUED-1234567890","refresh_token":"ref-XYZ"}""";

    public const string QuoteNifty = """{"s":"ok","code":200,"d":[{"n":"NSE:NIFTY50-INDEX","s":"ok","v":{"lp":25900.5,"open_price":25850,"ch":50.5}}]}""";

    public const string QuoteOption = """{"s":"ok","code":200,"d":[{"n":"NSE:NIFTYOPT25850CE","s":"ok","v":{"lp":182.5}}]}""";

    public const string ExpiriesOnly = """
        {"s":"ok","code":200,"message":"","data":{"callOi":1,"putOi":1,"expiryData":[
          {"date":"22-12-2026","expiry":"1000000001"},
          {"date":"29-12-2026","expiry":"1000000002"},
          {"date":"26-01-2027","expiry":"1000000003"}],
         "optionsChain":[{"symbol":"NSE:NIFTY50-INDEX","strike_price":-1,"option_type":"","ltp":25900}]}}
        """;

    private static readonly string[] Rights = ["CE", "PE"];

    public static string Chain(params decimal[] strikes)
    {
        string rows = string.Join(',', strikes.SelectMany(k => Rights.Select(t =>
            "{\"symbol\":\"NSE:NIFTYOPT" + k.ToString(System.Globalization.CultureInfo.InvariantCulture) + t + "\",\"strike_price\":" + k.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"option_type\":\"" + t + "\",\"ltp\":100}")));
        return "{\"s\":\"ok\",\"code\":200,\"message\":\"\",\"data\":{\"expiryData\":[{\"date\":\"22-12-2026\",\"expiry\":\"1000000001\"}],"
            + "\"optionsChain\":[{\"symbol\":\"NSE:NIFTY50-INDEX\",\"strike_price\":-1,\"option_type\":\"\",\"ltp\":25900}," + rows + "]}}";
    }
}
