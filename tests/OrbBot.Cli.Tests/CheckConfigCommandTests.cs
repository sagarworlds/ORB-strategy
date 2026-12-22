namespace OrbBot.Cli.Tests;

/// <summary>`orbbot check-config`: everything the bot needs before the morning, in one pass.</summary>
public sealed class CheckConfigCommandTests : IDisposable
{
    private readonly CliHarness _h = new();

    public void Dispose() => _h.Dispose();

    private Task<(int Code, string Out, string Error)> Check() => _h.RunAsync(["check-config", "--config", _h.ConfigPath, "--log-dir", _h.Logs]);

    private void Good(string? config = null)
    {
        _h.WriteFullCalendar();
        _h.WriteConfig(config ?? LiveConfig.Json(_h));
    }

    [Fact]
    public async Task A_good_setup_passes_and_says_what_it_checked()
    {
        Good();

        (int code, string output, _) = await Check();

        Assert.Equal(0, code);
        Assert.Contains("ok    Strategy settings are valid; watching NIFTY, SENSEX.", output, StringComparison.Ordinal);
        Assert.Contains("orders None. Mode: alerts only.", output, StringComparison.Ordinal);
        Assert.Contains("Telegram is configured", output, StringComparison.Ordinal);
        Assert.Contains("holiday calendar covers this year and next", output, StringComparison.Ordinal);
        Assert.Contains("No Fyers login for today yet", output, StringComparison.Ordinal);
        Assert.EndsWith("The bot can run.\n", output.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("ERROR", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_secrets_are_all_reported_at_once_and_block_the_bot()
    {
        _h.WriteFullCalendar();
        _h.WriteConfig("""{ "Notifications": { "Channels": ["Telegram"] } }""");

        (int code, string output, _) = await Check();

        Assert.Equal(2, code);
        Assert.Contains("ERROR Fyers:AppId is missing", output, StringComparison.Ordinal);
        Assert.Contains("ERROR Fyers:SecretKey is missing", output, StringComparison.Ordinal);
        Assert.Contains("ERROR Telegram:BotToken is missing", output, StringComparison.Ordinal);
        Assert.Contains("ERROR Telegram:ChatId is missing", output, StringComparison.Ordinal);
        Assert.Contains("cannot run until the errors above are fixed", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_calendar_says_how_to_create_it()
    {
        _h.WriteConfig(LiveConfig.Json(_h));

        (int code, string output, _) = await Check();

        Assert.Equal(2, code);
        Assert.Contains("holidays.example.json", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_calendar_missing_next_year_is_a_warning_not_an_error()
    {
        File.WriteAllText(_h.CalendarPath, """{ "NSE": { "2026": { "holidays": [] } }, "BSE": { "2026": { "holidays": [] } } }""");
        _h.WriteConfig(LiveConfig.Json(_h));

        (int code, string output, _) = await Check();

        Assert.Equal(0, code);
        Assert.Contains("WARN  Holiday calendar has no 2027 entry for Nse", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_Telegram_the_bot_can_run_but_the_owner_is_warned_about_the_phone()
    {
        Good(LiveConfig.Json(_h, channels: "\"Console\""));

        (int code, string output, _) = await Check();

        Assert.Equal(0, code);
        Assert.Contains("WARN  Telegram is not in Notifications:Channels", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_STOP_file_is_called_out()
    {
        Good();
        File.WriteAllText(Path.Combine(_h.Root, "STOP"), string.Empty);

        (_, string output, _) = await Check();

        Assert.Contains("WARN  A STOP file exists", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Test34_live_mode_is_refused_without_the_env_var_or_a_static_ip_and_names_both()
    {
        Good(LiveConfig.Json(_h, mode: "Live"));

        (int code, string output, _) = await Check();

        Assert.Equal(2, code);
        Assert.Contains("ORBBOT_ENABLE_LIVE_ORDERS", output, StringComparison.Ordinal);
        Assert.Contains("Execution:StaticIp", output, StringComparison.Ordinal);
        Assert.Contains("no live order adapter", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_mode_is_refused()
    {
        Good(LiveConfig.Json(_h, mode: "Papper"));

        (int code, string output, _) = await Check();

        Assert.Equal(2, code);
        Assert.Contains("Execution:Mode 'Papper' is not a mode", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Paper_mode_runs_and_warns_about_a_missing_loss_limit()
    {
        Good(LiveConfig.Json(_h, mode: "Paper"));

        (int code, string output, _) = await Check();

        Assert.Equal(0, code);
        Assert.Contains("Mode: paper trading (simulated orders; no real order is ever sent).", output, StringComparison.Ordinal);
        Assert.Contains("WARN  No loss limit is set", output, StringComparison.Ordinal);
        Assert.Contains("Paper fills assume 0.5% slippage", output, StringComparison.Ordinal);
        Assert.DoesNotContain("ERROR", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Paper_mode_warns_when_lot_sizes_come_from_the_config()
    {
        Good(LiveConfig.Json(_h, mode: "Paper", execution: ", \"MaxLossPerTradeRupees\": 3000, \"LotSizes\": { \"NIFTY\": 75 }"));

        (int code, string output, _) = await Check();

        Assert.Equal(0, code);
        Assert.Contains("WARN  Lot sizes for NIFTY come from Execution:LotSizes", output, StringComparison.Ordinal);
        Assert.DoesNotContain("No loss limit is set", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_mode_and_the_execution_adapter_must_agree()
    {
        Good(LiveConfig.Json(_h, mode: "Paper").Replace("\"Execution\": \"Paper\"", "\"Execution\": \"None\"", StringComparison.Ordinal));

        (int code, string output, _) = await Check();

        Assert.Equal(2, code);
        Assert.Contains("Providers:Execution is 'None' but Execution:Mode is 'Paper'", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_bad_paper_setting_is_named()
    {
        Good(LiveConfig.Json(_h, mode: "Paper", extra: ", \"Paper\": { \"SlippagePercent\": \"lots\" }"));

        (int code, string output, _) = await Check();

        Assert.Equal(2, code);
        Assert.Contains("Paper:SlippagePercent 'lots' is not a number", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_provider_lists_the_ones_that_exist()
    {
        Good(LiveConfig.Json(_h).Replace("\"MarketData\": \"Fyers\"", "\"MarketData\": \"Zerodha\"", StringComparison.Ordinal));

        (int code, string output, _) = await Check();

        Assert.Equal(2, code);
        Assert.Contains("Providers:MarketData 'Zerodha' is not an available adapter; use one of: Fyers.", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_bad_strategy_setting_is_named()
    {
        Good(LiveConfig.Json(_h, extra: ", \"Orb\": { \"MaxTradesPerDay\": 3 }"));

        (int code, string output, _) = await Check();

        Assert.Equal(2, code);
        Assert.Contains("Orb:MaxTradesPerDay", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_created_is_an_error()
    {
        Good();
        File.WriteAllText(_h.Tokens, "a file where the token folder should go");

        (int code, string output, _) = await Check();

        Assert.Equal(2, code);
        Assert.Contains("ERROR Cannot create the encrypted token folder", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_secret_value_is_ever_printed()
    {
        Good();

        (_, string output, string error) = await Check();

        Assert.DoesNotContain(LiveConfig.AppSecret, output + error, StringComparison.Ordinal);
        Assert.DoesNotContain("BOT-TOKEN-SECRET", output + error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_option_prints_the_usage()
    {
        (int code, _, string error) = await _h.RunAsync(["check-config", "--bogus"]);

        Assert.Equal(2, code);
        Assert.Contains("orbbot check-config", error, StringComparison.Ordinal);
    }
}
