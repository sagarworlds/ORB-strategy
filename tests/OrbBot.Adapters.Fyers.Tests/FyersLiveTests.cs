using System.Net;
using System.Web;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using OrbBot.Application.Live;
using OrbBot.Core.Domain;
using OrbBot.Core.Engines;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;
using OrbBot.Core.Throttling;
using OrbBot.Core.Time;

namespace OrbBot.Adapters.Fyers.Tests;

/// <summary>The live Fyers pieces over a scripted server: login, quotes and the option chain.</summary>
public sealed class FyersLiveTests
{
    private const string Secret = "tok-ISSUED-1234567890";
    private static readonly DateOnly Today = new(2026, 12, 22);

    private readonly FakeTimeProvider _clock = new(Ist.At(Today, new TimeOnly(9, 0)));
    private readonly InMemoryTokenStore _store = new();
    private readonly ListLogger<FyersBrokerSession> _log = new();

    private static FyersOptions Options() => new()
    {
        AppId = "APP-1",
        SecretKey = "SECRET-1",
        RedirectUri = new Uri("http://127.0.0.1:5005/callback"),
        MaxCallsPerSecond = 1_000,
        MaxCallsPerMinute = 1_000,
        MaxCallsPerDay = 100_000,
    };

    private FyersBrokerSession Session(ScriptedFyers fyers) =>
        new(new HttpClient(fyers), Options(), _store, _clock, _log);

    private CallThrottle Throttle(FyersOptions o) => new(o.RateLimits(), _clock);

    // ---- session and login ----

    [Fact]
    public async Task With_no_token_the_owner_is_sent_to_the_login_link_and_the_same_link_is_reused()
    {
        FyersBrokerSession session = Session(new ScriptedFyers());

        SessionNeedsLogin first = Assert.IsType<SessionNeedsLogin>(await session.GetStatusAsync(CancellationToken.None));
        SessionNeedsLogin second = Assert.IsType<SessionNeedsLogin>(await session.GetStatusAsync(CancellationToken.None));

        Assert.Equal(first.LoginUrl, second.LoginUrl);
        System.Collections.Specialized.NameValueCollection query = HttpUtility.ParseQueryString(first.LoginUrl.Query);
        Assert.Equal("APP-1", query["client_id"]);
        Assert.Equal("http://127.0.0.1:5005/callback", query["redirect_uri"]);
        Assert.Equal("code", query["response_type"]);
        Assert.Matches("^[0-9a-f]{24}$", query["state"]!);
        Assert.DoesNotContain("SECRET-1", first.LoginUrl.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_token_from_an_earlier_day_means_login_again_without_asking_Fyers()
    {
        _store.Tokens[FyersBrokerSession.Name] = new StoredToken(Secret, Today.AddDays(-1));
        var fyers = new ScriptedFyers();

        SessionStatus status = await Session(fyers).GetStatusAsync(CancellationToken.None);

        Assert.IsType<SessionNeedsLogin>(status);
        Assert.Empty(fyers.Requests);
    }

    [Fact]
    public async Task Todays_token_is_checked_with_Fyers_and_means_ready()
    {
        _store.Tokens[FyersBrokerSession.Name] = new StoredToken(Secret, Today);
        ScriptedFyers fyers = new ScriptedFyers().Route("/api/v3/profile", LiveFixtures.ProfileOk);

        SessionStatus status = await Session(fyers).GetStatusAsync(CancellationToken.None);

        Assert.IsType<SessionReady>(status);
        Assert.Equal($"APP-1:{Secret}", Assert.Single(fyers.Requests).Authorization);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "{}")]
    [InlineData(HttpStatusCode.OK, Fixtures.BadToken)]
    public async Task A_token_Fyers_rejects_means_login_again(HttpStatusCode status, string body)
    {
        _store.Tokens[FyersBrokerSession.Name] = new StoredToken(Secret, Today);
        ScriptedFyers fyers = new ScriptedFyers().Route("/api/v3/profile", body, status);

        Assert.IsType<SessionNeedsLogin>(await Session(fyers).GetStatusAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_network_failure_is_a_session_error_not_a_crash()
    {
        _store.Tokens[FyersBrokerSession.Name] = new StoredToken(Secret, Today);
        ScriptedFyers fyers = new ScriptedFyers().Route("/api/v3/profile", _ => throw new HttpRequestException("no route"));

        Assert.Contains("Could not reach Fyers", Assert.IsType<SessionError>(await Session(fyers).GetStatusAsync(CancellationToken.None)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Finishing_the_login_with_the_redirect_url_exchanges_the_code_and_stores_todays_token()
    {
        ScriptedFyers fyers = new ScriptedFyers().Route("/api/v3/validate-authcode", LiveFixtures.TokenOk);
        FyersBrokerSession session = Session(fyers);
        var link = (SessionNeedsLogin)await session.GetStatusAsync(CancellationToken.None);
        string state = HttpUtility.ParseQueryString(link.LoginUrl.Query)["state"]!;

        SessionStatus result = await session.CompleteLoginAsync($"http://127.0.0.1:5005/callback?s=ok&code=200&auth_code=THE-CODE&state={state}", CancellationToken.None);

        Assert.IsType<SessionReady>(result);
        Seen post = Assert.Single(fyers.Requests);
        Assert.Equal(HttpMethod.Post, post.Method);
        Assert.Contains("\"grant_type\":\"authorization_code\"", post.Body, StringComparison.Ordinal);
        Assert.Contains("\"code\":\"THE-CODE\"", post.Body, StringComparison.Ordinal);
        Assert.Contains("\"appIdHash\":\"" + FyersBrokerSession.AppIdHash("APP-1", "SECRET-1") + "\"", post.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-1", post.Body, StringComparison.Ordinal);   // only the hash is sent, never the secret itself
        StoredToken stored = _store.Tokens[FyersBrokerSession.Name];
        Assert.Equal((Secret, Today), (stored.AccessToken, stored.IssuedOn));
    }

    [Fact]
    public void The_app_id_hash_is_sha256_of_app_id_colon_secret_in_lowercase_hex()
    {
        // sha256("APP-1:SECRET-1"), computed independently of the code under test.
        Assert.Equal("989d00305c53adf14c3666959a7ff25fc0642ad1d056f3415e25360de32485b4", FyersBrokerSession.AppIdHash("APP-1", "SECRET-1"));
        Assert.NotEqual(FyersBrokerSession.AppIdHash("APP-1", "SECRET-1"), FyersBrokerSession.AppIdHash("APP-1", "SECRET-2"));
    }

    [Fact]
    public async Task A_bare_code_pasted_from_the_phone_is_accepted()
    {
        ScriptedFyers fyers = new ScriptedFyers().Route("/api/v3/validate-authcode", LiveFixtures.TokenOk);

        SessionStatus result = await Session(fyers).CompleteLoginAsync("eyJhbGciOiJIUzI1NiJ9.some-long-code-value", CancellationToken.None);

        Assert.IsType<SessionReady>(result);
        Assert.Contains("eyJhbGciOiJIUzI1NiJ9.some-long-code-value", Assert.Single(fyers.Requests).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_url_from_another_login_link_is_refused_before_anything_is_sent()
    {
        var fyers = new ScriptedFyers();
        FyersBrokerSession session = Session(fyers);
        await session.GetStatusAsync(CancellationToken.None);   // makes this run's link, and its state

        SessionStatus result = await session.CompleteLoginAsync("http://127.0.0.1:5005/callback?auth_code=X&state=somebody-elses", CancellationToken.None);

        Assert.Contains("not made by this bot run", Assert.IsType<SessionError>(result).Message, StringComparison.Ordinal);
        Assert.Empty(fyers.Requests);
        Assert.Empty(_store.Tokens);
    }

    [Fact]
    public async Task When_Fyers_refuses_the_code_the_reason_is_reported_and_nothing_is_stored()
    {
        ScriptedFyers fyers = new ScriptedFyers().Route("/api/v3/validate-authcode", """{"s":"error","code":-501,"message":"auth code expired"}""", HttpStatusCode.BadRequest);

        SessionStatus result = await Session(fyers).CompleteLoginAsync("http://127.0.0.1:5005/callback?auth_code=OLD", CancellationToken.None);

        Assert.Contains("auth code expired", Assert.IsType<SessionError>(result).Message, StringComparison.Ordinal);
        Assert.Empty(_store.Tokens);
    }

    [Fact]
    public async Task The_login_payload_and_the_issued_token_never_reach_the_log_or_an_error()
    {
        ScriptedFyers fyers = new ScriptedFyers().Route("/api/v3/validate-authcode", LiveFixtures.TokenOk);
        FyersBrokerSession session = Session(fyers);

        SessionStatus ok = await session.CompleteLoginAsync("http://127.0.0.1:5005/callback?auth_code=ULTRA-SECRET-CODE", CancellationToken.None);
        SessionStatus bad = await session.CompleteLoginAsync("http://127.0.0.1:5005/callback?nothing=here", CancellationToken.None);

        Assert.IsType<SessionReady>(ok);
        Assert.All(_log.Messages, m =>
        {
            Assert.DoesNotContain("ULTRA-SECRET-CODE", m, StringComparison.Ordinal);
            Assert.DoesNotContain(Secret, m, StringComparison.Ordinal);
        });
        Assert.DoesNotContain("nothing=here", Assert.IsType<SessionError>(bad).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("two words", false)]
    [InlineData("not a url ://", false)]
    [InlineData("http://127.0.0.1:5005/callback?s=error", false)]
    [InlineData("http://127.0.0.1:5005/callback?auth_code=", false)]
    [InlineData("http://127.0.0.1:5005/callback?auth_code=ABC", true)]
    [InlineData("http://127.0.0.1:5005/callback?code=ABC", true)]
    [InlineData("  ABCDEFGHIJKLMNOP  ", true)]
    public void Auth_codes_are_found_in_what_the_owner_pastes(string payload, bool found)
    {
        (string? code, string? problem) = FyersBrokerSession.ExtractAuthCode(payload, null);

        Assert.Equal(found, code is not null);
        Assert.Equal(!found, problem is not null);
        if (problem is not null)
        {
            Assert.DoesNotContain("ABC", problem, StringComparison.Ordinal);
        }
    }

    // ---- credentials ----

    [Fact]
    public async Task Stored_credentials_use_todays_token_only()
    {
        var credentials = new StoredFyersCredentials(Options(), _store, _clock);
        Assert.Null(await credentials.GetAuthorizationAsync(CancellationToken.None));

        _store.Tokens[FyersBrokerSession.Name] = new StoredToken(Secret, Today.AddDays(-1));
        Assert.Null(await credentials.GetAuthorizationAsync(CancellationToken.None));

        _store.Tokens[FyersBrokerSession.Name] = new StoredToken(Secret, Today);
        Assert.Equal($"APP-1:{Secret}", await credentials.GetAuthorizationAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Without_a_token_a_read_says_login_required_and_sends_nothing()
    {
        var fyers = new ScriptedFyers();
        FyersOptions o = Options();
        var quotes = new FyersQuoteClient(new HttpClient(fyers), o, new StoredFyersCredentials(o, _store, _clock), Throttle(o), null, _clock, NullLogger<FyersQuoteClient>.Instance);

        MarketDataException ex = await Assert.ThrowsAsync<MarketDataException>(() => quotes.GetQuoteAsync(InstrumentRef.Spot(Underlying.Nifty), CancellationToken.None));

        Assert.Equal(MarketDataFailure.LoginRequired, ex.Failure);
        Assert.Empty(fyers.Requests);
    }

    // ---- quotes ----

    private FyersQuoteClient QuotesOver(ScriptedFyers fyers, IFyersSymbolResolver? resolver = null)
    {
        FyersOptions o = Options();
        _store.Tokens[FyersBrokerSession.Name] = new StoredToken(Secret, Today);
        return new FyersQuoteClient(new HttpClient(fyers), o, new StoredFyersCredentials(o, _store, _clock), Throttle(o), resolver, _clock, NullLogger<FyersQuoteClient>.Instance);
    }

    [Fact]
    public async Task An_index_quote_is_asked_for_by_its_Fyers_symbol_and_read_as_the_last_price()
    {
        ScriptedFyers fyers = new ScriptedFyers().Route("/data/quotes", LiveFixtures.QuoteNifty);

        Quote quote = await QuotesOver(fyers).GetQuoteAsync(InstrumentRef.Spot(Underlying.Nifty), CancellationToken.None);

        Assert.Equal(25_900.5m, quote.LastTradedPrice);
        Assert.Null(quote.Delta);
        Assert.Equal("NSE:NIFTY50-INDEX", HttpUtility.ParseQueryString(Assert.Single(fyers.Requests).Uri.Query)["symbols"]);
    }

    [Theory]
    [InlineData("""{"s":"ok","d":[]}""", MarketDataFailure.DataCorrupt)]
    [InlineData("""{"s":"ok","d":[{"n":"NSE:OTHER-INDEX","s":"ok","v":{"lp":1}}]}""", MarketDataFailure.DataCorrupt)]
    [InlineData("""{"s":"ok","d":[{"n":"NSE:NIFTY50-INDEX","s":"ok","v":{"lp":0}}]}""", MarketDataFailure.DataCorrupt)]
    [InlineData("""{"s":"ok","d":[{"n":"NSE:NIFTY50-INDEX","s":"ok","v":{}}]}""", MarketDataFailure.DataCorrupt)]
    [InlineData("""{"s":"ok","d":[{"n":"NSE:NIFTY50-INDEX","s":"error"}]}""", MarketDataFailure.ProviderError)]
    [InlineData("""{"s":"ok"}""", MarketDataFailure.DataCorrupt)]
    [InlineData(Fixtures.BadToken, MarketDataFailure.LoginRequired)]
    [InlineData("not json", MarketDataFailure.DataCorrupt)]
    public void A_quote_response_that_is_not_a_clear_price_is_refused(string json, MarketDataFailure expected)
    {
        Assert.Equal(expected, Assert.Throws<MarketDataException>(() => FyersQuoteClient.ParseLastPrice(json, "NSE:NIFTY50-INDEX")).Failure);
    }

    [Fact]
    public async Task An_option_quote_needs_its_symbol_from_the_catalog_and_without_one_nothing_is_sent()
    {
        var fyers = new ScriptedFyers();
        var option = InstrumentRef.Option(Underlying.Nifty, new DateOnly(2026, 12, 29), 25_850m, OptionRight.Call);

        MarketDataException ex = await Assert.ThrowsAsync<MarketDataException>(() => QuotesOver(fyers).GetQuoteAsync(option, CancellationToken.None));

        Assert.Equal(MarketDataFailure.InvalidRequest, ex.Failure);
        Assert.Contains("catalog", ex.Message, StringComparison.Ordinal);
        Assert.Empty(fyers.Requests);
    }

    // ---- option chain and the whole planning path ----

    private (FyersOptionChainCatalog Catalog, ScriptedFyers Fyers) CatalogOver(Func<Uri, HttpResponseMessage>? chain = null)
    {
        FyersOptions o = Options();
        _store.Tokens[FyersBrokerSession.Name] = new StoredToken(Secret, Today);
        ScriptedFyers fyers = new ScriptedFyers().Route("/data/options-chain-v3", chain ?? (uri =>
            RecordedFyersHandlerJson(HttpUtility.ParseQueryString(uri.Query)["timestamp"] is null ? LiveFixtures.ExpiriesOnly : LiveFixtures.Chain(25_750m, 25_800m, 25_850m, 25_900m, 25_950m))));
        return (new FyersOptionChainCatalog(new HttpClient(fyers), o, new StoredFyersCredentials(o, _store, _clock), Throttle(o), _clock, NullLogger<FyersOptionChainCatalog>.Instance), fyers);
    }

    private static HttpResponseMessage RecordedFyersHandlerJson(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    [Fact]
    public async Task The_nearest_expiry_is_the_listed_one_on_or_after_the_trade_date_even_if_it_expires_that_day()
    {
        (FyersOptionChainCatalog catalog, _) = CatalogOver();

        Assert.Equal(new DateOnly(2026, 12, 22), await catalog.GetNearestExpiryAsync(Underlying.Nifty, new DateOnly(2026, 12, 22), CancellationToken.None));
        Assert.Equal(new DateOnly(2026, 12, 29), await catalog.GetNearestExpiryAsync(Underlying.Nifty, new DateOnly(2026, 12, 23), CancellationToken.None));
    }

    [Fact]
    public async Task The_expiry_list_is_fetched_once()
    {
        (FyersOptionChainCatalog catalog, ScriptedFyers fyers) = CatalogOver();

        await catalog.GetNearestExpiryAsync(Underlying.Nifty, new DateOnly(2026, 12, 22), CancellationToken.None);
        await catalog.GetNearestExpiryAsync(Underlying.Nifty, new DateOnly(2026, 12, 23), CancellationToken.None);

        Assert.Single(fyers.Requests);
    }

    [Fact]
    public async Task A_nearest_expiry_that_is_weeks_away_is_refused_because_the_data_is_not_what_we_think_it_is()
    {
        (FyersOptionChainCatalog catalog, _) = CatalogOver();

        MarketDataException ex = await Assert.ThrowsAsync<MarketDataException>(() => catalog.GetNearestExpiryAsync(Underlying.Nifty, new DateOnly(2026, 12, 30), CancellationToken.None));

        Assert.Equal(MarketDataFailure.DataCorrupt, ex.Failure);
        Assert.Contains("refusing", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Strikes_are_asked_for_with_the_chosen_expiry_named_and_come_back_sorted()
    {
        (FyersOptionChainCatalog catalog, ScriptedFyers fyers) = CatalogOver();

        IReadOnlyList<decimal> strikes = await catalog.GetStrikesAsync(Underlying.Nifty, new DateOnly(2026, 12, 29), CancellationToken.None);

        Assert.Equal([25_750m, 25_800m, 25_850m, 25_900m, 25_950m], strikes);
        Seen chainRequest = fyers.Requests[^1];
        System.Collections.Specialized.NameValueCollection query = HttpUtility.ParseQueryString(chainRequest.Uri.Query);
        Assert.Equal("NSE:NIFTY50-INDEX", query["symbol"]);
        Assert.Equal("1000000002", query["timestamp"]);   // the epoch Fyers listed for 29 Dec, not one we computed
    }

    [Fact]
    public async Task An_expiry_that_was_not_listed_is_refused()
    {
        (FyersOptionChainCatalog catalog, _) = CatalogOver();

        MarketDataException ex = await Assert.ThrowsAsync<MarketDataException>(() => catalog.GetStrikesAsync(Underlying.Nifty, new DateOnly(2026, 12, 30), CancellationToken.None));

        Assert.Equal(MarketDataFailure.InvalidRequest, ex.Failure);
    }

    [Fact]
    public async Task Option_symbols_are_known_only_after_their_strikes_were_listed()
    {
        (FyersOptionChainCatalog catalog, _) = CatalogOver();
        var call = InstrumentRef.Option(Underlying.Nifty, new DateOnly(2026, 12, 29), 25_850m, OptionRight.Call);
        var put = InstrumentRef.Option(Underlying.Nifty, new DateOnly(2026, 12, 29), 25_850m, OptionRight.Put);
        Assert.False(catalog.TryResolve(call, out _));

        await catalog.GetStrikesAsync(Underlying.Nifty, new DateOnly(2026, 12, 29), CancellationToken.None);

        Assert.True(catalog.TryResolve(call, out string callSymbol));
        Assert.True(catalog.TryResolve(put, out string putSymbol));
        Assert.Equal("NSE:NIFTYOPT25850CE", callSymbol);
        Assert.Equal("NSE:NIFTYOPT25850PE", putSymbol);
        Assert.False(catalog.TryResolve(InstrumentRef.Option(Underlying.Nifty, new DateOnly(2026, 12, 22), 25_850m, OptionRight.Call), out _));
    }

    [Fact]
    public async Task Lot_and_tick_size_are_refused_rather_than_invented()
    {
        (FyersOptionChainCatalog catalog, _) = CatalogOver();
        var call = InstrumentRef.Option(Underlying.Nifty, new DateOnly(2026, 12, 29), 25_850m, OptionRight.Call);

        MarketDataException ex = await Assert.ThrowsAsync<MarketDataException>(() => catalog.GetContractAsync(call, CancellationToken.None));

        Assert.Contains("instrument master", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"s":"ok","data":{"expiryData":[],"optionsChain":[]}}""")]
    [InlineData("""{"s":"ok","data":{"expiryData":[{"date":"2026-12-22","expiry":"1"}]}}""")]
    [InlineData("""{"s":"ok","data":{"expiryData":[{"date":"22-12-2026"}]}}""")]
    [InlineData("""{"s":"ok"}""")]
    [InlineData("not json")]
    public void An_expiry_response_that_is_not_what_we_expect_is_refused(string json)
    {
        Assert.Equal(MarketDataFailure.DataCorrupt, Assert.Throws<MarketDataException>(() => FyersOptionChainCatalog.ParseExpiries(json)).Failure);
    }

    [Theory]
    [InlineData("""{"s":"ok","data":{"optionsChain":[{"symbol":"NSE:NIFTY50-INDEX","strike_price":-1,"option_type":""}]}}""")]
    [InlineData("""{"s":"ok","data":{"optionsChain":[{"symbol":"","strike_price":25850,"option_type":"CE"}]}}""")]
    [InlineData("""{"s":"ok","data":{"optionsChain":[{"symbol":"X","strike_price":0,"option_type":"CE"}]}}""")]
    [InlineData("""{"s":"ok","data":{"optionsChain":[{"symbol":"X","strike_price":"25850","option_type":"CE"}]}}""")]
    [InlineData("""{"s":"ok","data":{}}""")]
    public void A_chain_with_no_usable_option_rows_is_refused(string json)
    {
        Assert.Equal(MarketDataFailure.DataCorrupt, Assert.Throws<MarketDataException>(() => FyersOptionChainCatalog.ParseRows(json)).Failure);
    }

    [Fact]
    public void An_error_body_in_the_chain_keeps_its_meaning()
    {
        Assert.Equal(MarketDataFailure.LoginRequired, Assert.Throws<MarketDataException>(() => FyersOptionChainCatalog.ParseRows(Fixtures.BadToken)).Failure);
    }

    [Fact]
    public async Task The_whole_planning_path_picks_ITM_1_prices_it_and_labels_the_default_delta()
    {
        FyersOptions o = Options();
        (FyersOptionChainCatalog catalog, ScriptedFyers fyers) = CatalogOver();
        fyers.Route("/data/quotes", LiveFixtures.QuoteOption);
        var quotes = new FyersQuoteClient(new HttpClient(fyers), o, new StoredFyersCredentials(o, _store, _clock), Throttle(o), catalog, _clock, NullLogger<FyersQuoteClient>.Instance);
        var planner = new OptionPlanner(catalog, quotes, new OrbSettings(), NullLogger<OptionPlanner>.Instance);
        Signal signal = Signal.Create(Underlying.Nifty, Direction.Upside, Ist.At(new DateOnly(2026, 12, 23), new TimeOnly(9, 40)), 25_900m, [TriggerReason.FiveMinuteConfirmation], new OpeningRange(25_880m, 25_800m), [1m, 2m, 3m]);

        OptionPlan plan = await planner.PlanAsync(signal, new DateOnly(2026, 12, 23), CancellationToken.None);

        Assert.Null(plan.Unavailable);
        Assert.Equal(25_850m, plan.Option!.Strike);          // highest listed strike strictly below 25,900
        Assert.Equal(new DateOnly(2026, 12, 29), plan.Option.Expiry);
        Assert.Null(plan.Contract);                          // lot size is not in the chain
        Assert.True(plan.Estimates!.DeltaIsDefault);
        Assert.Equal(182.5m + (0.65m * -60m), plan.Estimates.AtStop);
        Assert.Equal("NSE:NIFTYOPT25850CE", HttpUtility.ParseQueryString(fyers.Requests[^1].Uri.Query)["symbols"]);
    }
}
