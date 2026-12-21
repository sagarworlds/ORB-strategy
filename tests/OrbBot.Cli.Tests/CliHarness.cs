using Microsoft.Extensions.Time.Testing;
using OrbBot.Adapters.Csv;
using OrbBot.Core.Domain;
using OrbBot.Core.Time;

namespace OrbBot.Cli.Tests;

/// <summary>A temp folder per test, a way to run a command in-process, and the hand-built worked-example data.</summary>
internal sealed class CliHarness : IDisposable
{
    public CliHarness()
    {
        Directory.CreateDirectory(Root);
    }

    public string Root { get; } = Path.Combine(Path.GetTempPath(), $"orbbot-cli-{Guid.NewGuid():N}");

    public string Data => Path.Combine(Root, "data");

    public string Reports => Path.Combine(Root, "reports");

    public string CalendarPath => Path.Combine(Root, "holidays.json");

    public string ConfigPath => Path.Combine(Root, "appsettings.json");

    public string Logs => Path.Combine(Root, "logs");

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 23, 3, 0, 0, TimeSpan.Zero));

    public void Dispose()
    {
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }

    public void WriteCalendar() =>
        File.WriteAllText(CalendarPath, """{ "NSE": { "2026": { "holidays": ["2026-12-25"] } }, "BSE": { "2026": { "holidays": ["2026-12-25"] } } }""");

    public void WriteConfig(string json) => File.WriteAllText(ConfigPath, json);

    /// <summary>A calendar that covers this year and next, so a check has nothing to warn about.</summary>
    public void WriteFullCalendar() =>
        File.WriteAllText(CalendarPath, """{ "NSE": { "2026": { "holidays": [] }, "2027": { "holidays": [] } }, "BSE": { "2026": { "holidays": [] }, "2027": { "holidays": [] } } }""");

    /// <summary>The Fyers key ring and token folders used by <see cref="LiveConfig"/>.</summary>
    public string Keys => Path.Combine(Root, "keys");

    public string Tokens => Path.Combine(Root, "tokens");

    public async Task<(int Code, string Out, string Error)> RunAsync(string[] args, HttpMessageHandler? handler = null, TextReader? input = null)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        int code = await CliApp.RunAsync(args, new CliEnvironment(output, error, Clock, handler, input), CancellationToken.None);
        return (code, output.ToString(), error.ToString());
    }

    /// <summary>Common options so a test never touches the real working folder.</summary>
    public string[] Backtest(params string[] extra) =>
        ["backtest", "--from", "2026-12-22", "--to", "2026-12-22", "--data", Data, "--calendar", CalendarPath, "--reports", Reports, "--config", ConfigPath, "--log-dir", Logs, .. extra];

    /// <summary>
    /// The worked example as CSV files: NIFTY range L 25,800 / H 25,880 on the 15-minute chart, 5-minute closes of 25,890 and
    /// 25,900, and 1-minute candles from 09:40 that reach T1 (25,960) at 10:22.
    /// </summary>
    public async Task WriteWorkedExampleAsync()
    {
        var store = new CsvCandleStore(Data);
        InstrumentRef nifty = InstrumentRef.Spot(Underlying.Nifty);
        var day = new DateOnly(2026, 12, 22);
        var month = new MonthRef(2026, 12);

        Candle Make(CandleInterval interval, string start, decimal open, decimal high, decimal low, decimal close) =>
            new(nifty, interval, Ist.At(day, TimeOnly.Parse(start, System.Globalization.CultureInfo.InvariantCulture)), open, high, low, close);

        await store.WriteMonthAsync(nifty, CandleInterval.FifteenMinutes, month, [Make(CandleInterval.FifteenMinutes, "09:15", 25_800m, 25_880m, 25_800m, 25_880m)], CancellationToken.None);
        await store.WriteMonthAsync(nifty, CandleInterval.FiveMinutes, month, [Make(CandleInterval.FiveMinutes, "09:30", 25_890m, 25_890m, 25_890m, 25_890m), Make(CandleInterval.FiveMinutes, "09:35", 25_900m, 25_900m, 25_900m, 25_900m)], CancellationToken.None);

        var minutes = new List<Candle>();
        for (DateTimeOffset t = Ist.At(day, new TimeOnly(9, 40)); t <= Ist.At(day, new TimeOnly(15, 14)); t += TimeSpan.FromMinutes(1))
        {
            string start = Ist.TimeOf(t).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            decimal high = start == "10:22" ? 25_965m : 25_900m;
            minutes.Add(Make(CandleInterval.OneMinute, start, 25_900m, high, 25_900m, 25_900m));
        }

        await store.WriteMonthAsync(nifty, CandleInterval.OneMinute, month, minutes, CancellationToken.None);
    }
}
