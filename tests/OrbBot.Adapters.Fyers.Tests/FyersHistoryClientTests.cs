using System.Net;
using System.Web;
using Microsoft.Extensions.Time.Testing;
using OrbBot.Adapters.ContractTests.Fakes;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Throttling;
using OrbBot.Core.Time;

namespace OrbBot.Adapters.Fyers.Tests;

/// <summary>Request shape, chunking, retries and secret handling of the Fyers history client.</summary>
public sealed class FyersHistoryClientTests
{
    private const string Secret = "tok-SECRET-1234567890";
    private static readonly InstrumentRef Nifty = InstrumentRef.Spot(Underlying.Nifty);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.Zero));
    private readonly ListLogger<FyersHistoryClient> _log = new();

    private (FyersHistoryClient Client, RecordedFyersHandler Handler) Create(IEnumerable<Candle>? candles = null, int maxAttempts = 3)
    {
        var options = new FyersOptions { AppId = "APP-ID", AccessToken = Secret, MaxCallsPerSecond = 1_000, MaxCallsPerMinute = 1_000, MaxCallsPerDay = 100_000, MaxAttempts = maxAttempts };
        var handler = new RecordedFyersHandler(candles ?? [], _clock);
        return (new FyersHistoryClient(new HttpClient(handler), options, new CallThrottle(options.RateLimits(), _clock), _clock, _log), handler);
    }

    private static DateTimeOffset Day(int month, int day) => Ist.At(new DateOnly(2026, month, day), TimeOnly.MinValue);

    private static Task<IReadOnlyList<Candle>> Fetch(FyersHistoryClient client, DateTimeOffset from, DateTimeOffset to, InstrumentRef? instrument = null) =>
        client.GetCandlesAsync(instrument ?? Nifty, CandleInterval.FiveMinutes, from, to, CancellationToken.None);

    [Fact]
    public async Task The_request_has_the_documented_shape_and_carries_the_token_only_in_the_header()
    {
        (FyersHistoryClient client, RecordedFyersHandler handler) = Create();

        await _clock.RunToCompletionAsync(Fetch(client, Day(12, 22), Day(12, 23)));

        SeenRequest request = Assert.Single(handler.Requests);
        Assert.Equal("/data/history", request.Uri.AbsolutePath);
        System.Collections.Specialized.NameValueCollection query = HttpUtility.ParseQueryString(request.Uri.Query);
        Assert.Equal("NSE:NIFTY50-INDEX", query["symbol"]);
        Assert.Equal("5", query["resolution"]);
        Assert.Equal("1", query["date_format"]);
        Assert.Equal("2026-12-22", query["range_from"]);
        Assert.Equal("2026-12-22", query["range_to"]);
        Assert.Equal($"APP-ID:{Secret}", request.Authorization);
        Assert.DoesNotContain(Secret, request.Uri.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_range_longer_than_100_days_is_split_into_contiguous_chunks()
    {
        (FyersHistoryClient client, RecordedFyersHandler handler) = Create();

        await _clock.RunToCompletionAsync(Fetch(client, Day(1, 1), new DateTimeOffset(2026, 9, 1, 0, 0, 0, Ist.Offset)));

        (DateOnly From, DateOnly To)[] spans = handler.Requests
            .Select(r => HttpUtility.ParseQueryString(r.Uri.Query))
            .Select(q => (DateOnly.Parse(q["range_from"]!, System.Globalization.CultureInfo.InvariantCulture), DateOnly.Parse(q["range_to"]!, System.Globalization.CultureInfo.InvariantCulture)))
            .ToArray();

        Assert.Equal(3, spans.Length);
        Assert.All(spans, s => Assert.True(s.To.DayNumber - s.From.DayNumber + 1 <= 100));
        Assert.Equal(new DateOnly(2026, 1, 1), spans[0].From);
        Assert.Equal(new DateOnly(2026, 8, 31), spans[^1].To);
        for (int i = 1; i < spans.Length; i++)
        {
            Assert.Equal(spans[i - 1].To.AddDays(1), spans[i].From);
        }
    }

    [Fact]
    public async Task A_transient_server_error_is_retried_with_a_growing_wait_and_then_succeeds()
    {
        (FyersHistoryClient client, RecordedFyersHandler handler) = Create(CandleFactory.Series(Underlying.Nifty, CandleInterval.FiveMinutes, new DateOnly(2026, 12, 22), "09:15", 3, 25_800m));
        handler.Script = n => n <= 2 ? RecordedFyersHandler.Json(HttpStatusCode.ServiceUnavailable, "down") : null;

        IReadOnlyList<Candle> result = await _clock.RunToCompletionAsync(Fetch(client, Day(12, 22), Day(12, 23)));

        Assert.Equal(3, result.Count);
        Assert.Equal(3, handler.Requests.Count);
        TimeSpan firstGap = handler.Requests[1].At - handler.Requests[0].At;
        TimeSpan secondGap = handler.Requests[2].At - handler.Requests[1].At;
        Assert.True(firstGap >= TimeSpan.FromSeconds(1), $"first retry came after {firstGap}");
        Assert.True(secondGap >= TimeSpan.FromSeconds(2), $"second retry came after {secondGap}");
    }

    [Fact]
    public async Task When_every_attempt_fails_the_failure_is_reported_after_the_configured_attempts()
    {
        (FyersHistoryClient client, RecordedFyersHandler handler) = Create();
        handler.Script = _ => RecordedFyersHandler.Json(HttpStatusCode.BadGateway, "bad");

        MarketDataException ex = await Assert.ThrowsAsync<MarketDataException>(() => _clock.RunToCompletionAsync(Fetch(client, Day(12, 22), Day(12, 23))));

        Assert.Equal(MarketDataFailure.Unavailable, ex.Failure);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task Rate_limiting_by_the_provider_is_retried_then_reported_as_rate_limited()
    {
        (FyersHistoryClient client, RecordedFyersHandler handler) = Create();
        handler.Script = _ => RecordedFyersHandler.Json(HttpStatusCode.TooManyRequests, Fixtures.RateLimited);

        MarketDataException ex = await Assert.ThrowsAsync<MarketDataException>(() => _clock.RunToCompletionAsync(Fetch(client, Day(12, 22), Day(12, 23))));

        Assert.Equal(MarketDataFailure.RateLimited, ex.Failure);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "")]
    [InlineData(HttpStatusCode.OK, Fixtures.BadToken)]
    public async Task A_rejected_token_is_not_retried_and_says_to_log_in(HttpStatusCode status, string body)
    {
        (FyersHistoryClient client, RecordedFyersHandler handler) = Create();
        handler.Script = _ => RecordedFyersHandler.Json(status, body);

        MarketDataException ex = await Assert.ThrowsAsync<MarketDataException>(() => _clock.RunToCompletionAsync(Fetch(client, Day(12, 22), Day(12, 23))));

        Assert.Equal(MarketDataFailure.LoginRequired, ex.Failure);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task The_token_never_appears_in_logs_or_error_messages()
    {
        (FyersHistoryClient client, RecordedFyersHandler handler) = Create();
        handler.Script = n => n == 1 ? RecordedFyersHandler.Json(HttpStatusCode.BadGateway, "bad") : RecordedFyersHandler.Json(HttpStatusCode.Unauthorized, "denied");

        MarketDataException ex = await Assert.ThrowsAsync<MarketDataException>(() => _clock.RunToCompletionAsync(Fetch(client, Day(12, 22), Day(12, 23))));

        Assert.DoesNotContain(Secret, ex.ToString(), StringComparison.Ordinal);
        Assert.NotEmpty(_log.Messages);
        Assert.All(_log.Messages, m => Assert.DoesNotContain(Secret, m, StringComparison.Ordinal));
        Assert.DoesNotContain(Secret, new FyersOptions { AccessToken = Secret }.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_instrument_the_adapter_cannot_map_is_refused_before_any_request()
    {
        (FyersHistoryClient client, RecordedFyersHandler handler) = Create();
        var option = InstrumentRef.Option(Underlying.Nifty, new DateOnly(2026, 12, 29), 25_850m, OptionRight.Call);

        MarketDataException ex = await Assert.ThrowsAsync<MarketDataException>(() => Fetch(client, Day(12, 22), Day(12, 23), option));

        Assert.Equal(MarketDataFailure.InvalidRequest, ex.Failure);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_provider_error_for_a_symbol_is_reported_not_swallowed()
    {
        (FyersHistoryClient client, RecordedFyersHandler handler) = Create();
        handler.Script = _ => RecordedFyersHandler.Json(HttpStatusCode.OK, Fixtures.InvalidSymbol);

        MarketDataException ex = await Assert.ThrowsAsync<MarketDataException>(() => _clock.RunToCompletionAsync(Fetch(client, Day(12, 22), Day(12, 23))));

        Assert.Equal(MarketDataFailure.InvalidRequest, ex.Failure);
    }

    [Fact]
    public void Options_without_credentials_are_reported_with_how_to_set_them()
    {
        IReadOnlyList<string> problems = new FyersOptions().Validate();

        Assert.Contains(problems, p => p.Contains("Fyers:AppId", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("Fyers:AccessToken", StringComparison.Ordinal) && p.Contains("user-secrets", StringComparison.Ordinal));
        Assert.Empty(new FyersOptions { AppId = "a", AccessToken = "t" }.Validate());
    }
}
