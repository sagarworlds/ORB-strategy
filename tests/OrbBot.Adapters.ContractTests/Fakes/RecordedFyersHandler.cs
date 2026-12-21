using System.Globalization;
using System.Net;
using System.Text;
using System.Web;
using OrbBot.Adapters.Fyers;
using OrbBot.Core.Domain;
using OrbBot.Core.Time;

namespace OrbBot.Adapters.ContractTests.Fakes;

/// <summary>One request the fake Fyers server saw.</summary>
/// <param name="Uri">The request address.</param>
/// <param name="Authorization">The Authorization header value.</param>
/// <param name="At">When it arrived, by the supplied clock.</param>
public sealed record SeenRequest(Uri Uri, string? Authorization, DateTimeOffset At);

/// <summary>
/// Stands in for the Fyers history endpoint without touching the network. It answers from a list of candles in the
/// layout the adapter expects (see docs/adapters/fyers.md). The responses are hand-built from the documented shape, not
/// captured from the live service, so replace them with real recordings once the owner can capture some.
/// </summary>
public sealed class RecordedFyersHandler : HttpMessageHandler
{
    private readonly IReadOnlyList<Candle> _candles;
    private readonly TimeProvider? _clock;

    /// <summary>Creates the handler.</summary>
    /// <param name="candles">What the fake server knows.</param>
    /// <param name="clock">Used to timestamp requests; optional.</param>
    public RecordedFyersHandler(IEnumerable<Candle> candles, TimeProvider? clock = null)
    {
        _candles = candles.ToList();
        _clock = clock;
    }

    /// <summary>Gets every request seen, in order.</summary>
    public List<SeenRequest> Requests { get; } = [];

    /// <summary>Gets or sets a script that can replace the answer to the nth request (1-based); return null to answer normally.</summary>
    public Func<int, HttpResponseMessage?>? Script { get; set; }

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(new SeenRequest(request.RequestUri!, request.Headers.TryGetValues("Authorization", out IEnumerable<string>? values) ? values.Single() : null, _clock?.GetUtcNow() ?? default));

        HttpResponseMessage? scripted = Script?.Invoke(Requests.Count);
        return Task.FromResult(scripted ?? Answer(request.RequestUri!));
    }

    /// <summary>Builds a JSON response with a status code and body.</summary>
    public static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private HttpResponseMessage Answer(Uri uri)
    {
        System.Collections.Specialized.NameValueCollection query = HttpUtility.ParseQueryString(uri.Query);
        if (!FyersSymbolMapper.TryFromFyers(query["symbol"] ?? string.Empty, out InstrumentRef? instrument))
        {
            return Json(HttpStatusCode.OK, """{"s":"error","code":-300,"message":"Please provide a valid symbol"}""");
        }

        CandleInterval interval = Enum.GetValues<CandleInterval>().Single(i => FyersSymbolMapper.Resolution(i) == query["resolution"]);
        DateOnly from = DateOnly.ParseExact(query["range_from"]!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        DateOnly to = DateOnly.ParseExact(query["range_to"]!, "yyyy-MM-dd", CultureInfo.InvariantCulture);

        Candle[] matching = _candles
            .Where(c => c.Instrument == instrument && c.Interval == interval && Ist.DateOf(c.Start) >= from && Ist.DateOf(c.Start) <= to)
            .OrderBy(c => c.Start)
            .ToArray();

        if (matching.Length == 0)
        {
            return Json(HttpStatusCode.OK, """{"s":"no_data","code":200,"message":"","nextTime":0}""");
        }

        string rows = string.Join(',', matching.Select(c => string.Create(
            CultureInfo.InvariantCulture,
            $"[{c.Start.ToUnixTimeSeconds()},{c.Open},{c.High},{c.Low},{c.Close},{c.Volume ?? 0}]")));
        return Json(HttpStatusCode.OK, $$"""{"s":"ok","code":200,"message":"","candles":[{{rows}}]}""");
    }
}
