using System.Net;
using OrbBot.Adapters.ContractTests.Fakes;
using OrbBot.Core.Domain;

namespace OrbBot.Cli.Tests;

/// <summary>`orbbot download` through the real stack with a fake Fyers server: no network, no real credentials.</summary>
public sealed class DownloadCommandTests : IDisposable
{
    private const string Secret = "tok-SECRET-abcdef";
    private readonly CliHarness _h = new();

    public void Dispose() => _h.Dispose();

    private string[] Download(string from, string to, params string[] extra) =>
        ["download", "--underlying", "NIFTY", "--interval", "5m", "--from", from, "--to", to, "--out", _h.Data, "--config", _h.ConfigPath, "--log-dir", _h.Logs, .. extra];

    private void WriteCredentials() => _h.WriteConfig($$"""{ "Fyers": { "AppId": "APP-1", "AccessToken": "{{Secret}}" } }""");

    private static IEnumerable<Candle> Candles(DateOnly day) =>
        CandleFactory.Series(Underlying.Nifty, CandleInterval.FiveMinutes, day, "09:15", 6, 25_800m);

    [Fact]
    public async Task A_finished_month_is_downloaded_then_skipped_on_the_next_run()
    {
        WriteCredentials();
        var handler = new RecordedFyersHandler(Candles(new DateOnly(2026, 11, 16)), _h.Clock);

        (int first, string out1, string err1) = await _h.RunAsync(Download("2026-11-01", "2026-11-30"), handler);
        (int second, string out2, _) = await _h.RunAsync(Download("2026-11-01", "2026-11-30"), handler);

        Assert.True(first == 0, err1);
        Assert.Contains("NIFTY 5m 2026-11: Downloaded (6 candles)", out1, StringComparison.Ordinal);
        Assert.Equal(0, second);
        Assert.Contains("2026-11: SkippedExisting", out2, StringComparison.Ordinal);
        Assert.Single(handler.Requests);
        Assert.Equal(7, File.ReadAllLines(Path.Combine(_h.Data, "NIFTY_5m_2026-11.csv")).Length);
        Assert.Equal($"APP-1:{Secret}", handler.Requests[0].Authorization);
    }

    [Fact]
    public async Task The_token_never_appears_in_the_output()
    {
        WriteCredentials();
        var handler = new RecordedFyersHandler(Candles(new DateOnly(2026, 11, 16)), _h.Clock);

        (_, string output, string error) = await _h.RunAsync(Download("2026-11-01", "2026-11-30"), handler);

        Assert.DoesNotContain(Secret, output, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, error, StringComparison.Ordinal);
        foreach (string log in Directory.Exists(_h.Logs) ? Directory.GetFiles(_h.Logs) : [])
        {
            Assert.DoesNotContain(Secret, File.ReadAllText(log), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task An_expired_token_stops_the_download_and_says_how_to_continue()
    {
        WriteCredentials();
        var handler = new RecordedFyersHandler([], _h.Clock) { Script = _ => RecordedFyersHandler.Json(HttpStatusCode.Unauthorized, "{}") };

        (int code, _, string error) = await _h.RunAsync(Download("2026-11-01", "2026-11-30"), handler);

        Assert.Equal(1, code);
        Assert.Contains("Log in", error, StringComparison.Ordinal);
        Assert.Contains("skipped", error, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_h.Data, "NIFTY_5m_2026-11.csv")));
    }

    [Fact]
    public async Task Missing_credentials_are_reported_with_how_to_set_them()
    {
        _h.WriteConfig("{}");

        (int code, _, string error) = await _h.RunAsync(Download("2026-11-01", "2026-11-30"), new RecordedFyersHandler([]));

        Assert.Equal(2, code);
        Assert.Contains("Fyers:AccessToken", error, StringComparison.Ordinal);
        Assert.Contains("user-secrets", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--provider", "zerodha", "Unknown provider")]
    [InlineData("--interval", "30m", "--interval must be")]
    [InlineData("--underlying", "FTSE", "not in Orb:Underlyings")]
    public async Task A_wrong_option_is_reported(string name, string value, string fragment)
    {
        WriteCredentials();
        string[] args = ReplaceOption(Download("2026-11-01", "2026-11-30"), name, value);

        (int code, _, string error) = await _h.RunAsync(args, new RecordedFyersHandler([]));

        Assert.Equal(2, code);
        Assert.Contains(fragment, error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_end_date_before_the_start_date_is_reported()
    {
        WriteCredentials();

        (int code, _, string error) = await _h.RunAsync(Download("2026-11-30", "2026-11-01"), new RecordedFyersHandler([]));

        Assert.Equal(2, code);
        Assert.Contains("--to is before --from", error, StringComparison.Ordinal);
    }

    private static string[] ReplaceOption(string[] args, string name, string value)
    {
        var list = args.ToList();
        int index = list.IndexOf(name);
        if (index >= 0)
        {
            list[index + 1] = value;
        }
        else
        {
            list.AddRange([name, value]);
        }

        return [.. list];
    }
}
