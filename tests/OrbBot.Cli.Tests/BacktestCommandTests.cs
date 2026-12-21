namespace OrbBot.Cli.Tests;

/// <summary>Phase 2 acceptance through the real command: the worked example reproduces spec test 1, and runs are repeatable.</summary>
public sealed class BacktestCommandTests : IDisposable
{
    private readonly CliHarness _h = new();

    public void Dispose() => _h.Dispose();

    private async Task Prepare()
    {
        _h.WriteCalendar();
        await _h.WriteWorkedExampleAsync();
    }

    [Fact]
    public async Task A_hand_built_CSV_of_the_worked_example_reproduces_spec_test_1()
    {
        await Prepare();

        (int code, string output, string error) = await _h.RunAsync(_h.Backtest("--underlying", "NIFTY"));

        Assert.True(code == 0, error);
        Assert.Contains("Completed: 1 (taken 1, skipped 0, superseded 0)", output, StringComparison.Ordinal);
        Assert.Contains("T1 wins: 1; stops: 0; time exits: 0; other exits: 0", output, StringComparison.Ordinal);
        Assert.Contains("total R: 1.00", output, StringComparison.Ordinal);

        string directory = Assert.Single(Directory.GetDirectories(_h.Reports));
        string[] trades = File.ReadAllLines(Path.Combine(directory, "trades.csv"));
        Assert.Equal(
            "2026-12-22,NIFTY,Upside,2026-12-22T09:40:00+05:30,25900,60,25840,25960,T1,2026-12-22T10:23:00+05:30,25960,1.0000,1,1m,FiveMinuteConfirmation",
            Assert.Single(trades.Skip(1)));
        Assert.Contains("2026-12-22,NIFTY,Upside,2026-12-22T09:40:00+05:30,25900,60,25840,Taken", File.ReadAllText(Path.Combine(directory, "signals.csv")), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(directory, "report.txt")));
        Assert.True(File.Exists(Path.Combine(directory, "settings.json")));
    }

    [Fact]
    public async Task Two_runs_on_the_same_data_and_settings_print_and_write_identical_output()
    {
        await Prepare();

        (int code1, string out1, _) = await _h.RunAsync(_h.Backtest());
        string dir1 = Assert.Single(Directory.GetDirectories(_h.Reports));
        Dictionary<string, byte[]> first = Directory.GetFiles(dir1).ToDictionary(f => Path.GetFileName(f)!, f => File.ReadAllBytes(f));
        Directory.Delete(dir1, recursive: true);

        (int code2, string out2, _) = await _h.RunAsync(_h.Backtest());
        string dir2 = Assert.Single(Directory.GetDirectories(_h.Reports));
        Dictionary<string, byte[]> second = Directory.GetFiles(dir2).ToDictionary(f => Path.GetFileName(f)!, f => File.ReadAllBytes(f));

        Assert.Equal((0, 0), (code1, code2));
        Assert.Equal(out1, out2);
        Assert.Equal(dir1, dir2);
        Assert.Equal(first.Keys.Order(), second.Keys.Order());
        Assert.All(first, file => Assert.Equal(file.Value, second[file.Key]));
    }

    [Fact]
    public async Task Different_settings_get_their_own_report_folder()
    {
        await Prepare();
        await _h.RunAsync(_h.Backtest());
        _h.WriteConfig("""{ "Orb": { "SkipRiskPercent": 0.5 } }""");

        (int code, _, _) = await _h.RunAsync(_h.Backtest());

        Assert.Equal(0, code);
        Assert.Equal(2, Directory.GetDirectories(_h.Reports).Length);
    }

    [Fact]
    public async Task Asking_only_for_an_underlying_with_no_data_reports_the_day_as_a_data_gap()
    {
        await Prepare();

        (int code, string output, _) = await _h.RunAsync(_h.Backtest("--underlying", "SENSEX"));

        Assert.Equal(0, code);
        Assert.Contains("Data-gap days: 2026-12-22", output, StringComparison.Ordinal);
        Assert.Contains("Underlyings: SENSEX", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_holiday_is_excluded_as_a_holiday_not_a_data_gap()
    {
        await Prepare();
        string[] args = ["backtest", "--from", "2026-12-25", "--to", "2026-12-25", "--data", _h.Data, "--calendar", _h.CalendarPath, "--reports", _h.Reports, "--config", _h.ConfigPath, "--log-dir", _h.Logs];

        (int code, string output, _) = await _h.RunAsync(args);

        Assert.Equal(0, code);
        Assert.Contains("Excluded: 1 (weekends 0, holidays 1, data gaps 0)", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_rupee_estimate_appears_only_when_asked_for_and_is_labelled()
    {
        await Prepare();

        (_, string without, _) = await _h.RunAsync(_h.Backtest());
        (_, string with, _) = await _h.RunAsync(_h.Backtest("--lot-size", "75", "--cost-per-trade", "100"));

        Assert.DoesNotContain("Rupee estimate", without, StringComparison.Ordinal);
        Assert.Contains("ROUGH ESTIMATE", with, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_from_date_prints_what_is_wrong_and_the_usage()
    {
        await Prepare();

        (int code, _, string error) = await _h.RunAsync(["backtest", "--to", "2026-12-22", "--data", _h.Data, "--calendar", _h.CalendarPath, "--config", _h.ConfigPath, "--log-dir", _h.Logs]);

        Assert.Equal(2, code);
        Assert.Contains("--from is required", error, StringComparison.Ordinal);
        Assert.Contains("orbbot backtest --from", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--from", "22-12-2026")]
    [InlineData("--bogus", "x")]
    [InlineData("--lots", "many")]
    public async Task Bad_options_exit_with_the_usage_code(string name, string value)
    {
        await Prepare();

        (int code, _, string error) = await _h.RunAsync(_h.Backtest(name, value));

        Assert.Equal(2, code);
        Assert.NotEmpty(error);
    }

    [Fact]
    public async Task A_missing_calendar_stops_the_run_and_says_how_to_create_it()
    {
        await _h.WriteWorkedExampleAsync();

        (int code, _, string error) = await _h.RunAsync(_h.Backtest());

        Assert.Equal(2, code);
        Assert.Contains("holidays.example.json", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_invalid_setting_stops_the_run_with_the_key_named()
    {
        await Prepare();
        _h.WriteConfig("""{ "Orb": { "MaxTradesPerDay": 2 } }""");

        (int code, string output, string error) = await _h.RunAsync(_h.Backtest());

        Assert.Equal(2, code);
        Assert.Contains("MaxTradesPerDay", error, StringComparison.Ordinal);
        Assert.Empty(output);
    }

    [Fact]
    public async Task Runners_mode_with_one_lot_is_refused_before_anything_runs()
    {
        await Prepare();
        _h.WriteConfig("""{ "Orb": { "ExitMode": "Runners" } }""");

        (int code, _, string error) = await _h.RunAsync(_h.Backtest());

        Assert.Equal(2, code);
        Assert.Contains("Runners", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_corrupt_CSV_stops_the_run_naming_the_file_and_line()
    {
        await Prepare();
        File.AppendAllText(Path.Combine(_h.Data, "NIFTY_5m_2026-12.csv"), "garbage\n");

        (int code, _, string error) = await _h.RunAsync(_h.Backtest());

        Assert.Equal(1, code);
        Assert.Contains("NIFTY_5m_2026-12.csv", error, StringComparison.Ordinal);
        Assert.Contains("line 4", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_command_or_an_unknown_one_prints_help()
    {
        (int none, string help, _) = await _h.RunAsync([]);
        (int unknown, _, string error) = await _h.RunAsync(["frobnicate"]);

        Assert.Equal(2, none);
        Assert.Contains("backtest", help, StringComparison.Ordinal);
        Assert.Equal(2, unknown);
        Assert.Contains("Unknown command 'frobnicate'", error, StringComparison.Ordinal);
        Assert.Equal(0, (await _h.RunAsync(["--help"])).Code);
    }
}
