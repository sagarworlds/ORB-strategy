using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using OrbBot.Adapters.ContractTests;
using OrbBot.Adapters.ContractTests.Fakes;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Throttling;

namespace OrbBot.Adapters.Fyers.Tests;

/// <summary>The Fyers adapter against the shared source contract, using recorded-style responses and no network.</summary>
public sealed class FyersCandleSourceContractTests : CandleSourceContract
{
    protected override ICandleSource CreateSource(IReadOnlyList<Candle> seed)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.Zero));
        var options = new FyersOptions { AppId = "app", AccessToken = "token", MaxCallsPerSecond = 1_000, MaxCallsPerMinute = 1_000, MaxCallsPerDay = 100_000 };
        var http = new HttpClient(new RecordedFyersHandler(seed, clock));
        return new FyersHistoryClient(http, options, new CallThrottle(options.RateLimits(), clock), clock, NullLogger<FyersHistoryClient>.Instance);
    }
}
