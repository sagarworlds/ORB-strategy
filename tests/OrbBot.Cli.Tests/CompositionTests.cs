using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OrbBot.Composition;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Infrastructure;
using OrbBot.Infrastructure.Journal;
using OrbBot.Notifications.Telegram;

namespace OrbBot.Cli.Tests;

/// <summary>Reading the configuration and wiring the real bot, over fakes for the network.</summary>
public sealed class CompositionTests : IDisposable
{
    private readonly CliHarness _h = new();

    public void Dispose() => _h.Dispose();

    private static IConfiguration Config(string json) => new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).Build();

    private OrbConfiguration Valid(string? json = null)
    {
        LoadResult<OrbConfiguration> read = OrbConfigurationReader.Read(Config(json ?? LiveConfig.Json(_h)));
        Assert.True(read.IsSuccess, string.Join("; ", read.Errors));
        return read.Value!;
    }

    private sealed class ScriptedTelegram : ITelegramApi
    {
        private readonly Queue<IReadOnlyList<TelegramUpdate>> _polls = new();

        public List<(long Chat, string Text)> Sent { get; } = [];

        public CancellationTokenSource? Stop { get; set; }

        public void Poll(params TelegramUpdate[] updates) => _polls.Enqueue(updates);

        public Task SendMessageAsync(long chatId, string text, CancellationToken ct)
        {
            Sent.Add((chatId, text));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<TelegramUpdate>> GetUpdatesAsync(long offset, int timeoutSeconds, CancellationToken ct)
        {
            if (_polls.Count == 0)
            {
                Stop?.Cancel();
                ct.ThrowIfCancellationRequested();
            }

            return Task.FromResult(_polls.Dequeue());
        }

        public Task DeleteMessageAsync(long chatId, int messageId, CancellationToken ct) => Task.CompletedTask;
    }

    [Fact]
    public void Paper_mode_reads_the_order_settings_and_turns_on_the_kill_switch_exit()
    {
        OrbConfiguration config = Valid(LiveConfig.Json(
            _h,
            mode: "Paper",
            execution: ", \"MaxLossPerTradeRupees\": 3000, \"MaxDailyLossRupees\": 5000, \"CostPerTradeRupees\": 90, \"EntryFillTimeoutSeconds\": 30, \"LotSizes\": { \"nifty\": 75, \"SENSEX\": 20 }",
            extra: ", \"Paper\": { \"SlippagePercent\": 0.25 }"));

        Assert.Equal(OrbBot.Core.Settings.ExecutionMode.Paper, config.Live.Mode);
        Assert.True(config.Live.ExitOnKillSwitch);
        Assert.Equal("paper", config.Live.OrdersLabel);
        Assert.Equal("Paper", config.Providers.Execution);
        Assert.Equal(3_000m, config.Orders.MaxLossPerTradeRupees);
        Assert.Equal(5_000m, config.Orders.MaxDailyLossRupees);
        Assert.Equal(90m, config.Orders.CostPerTradeRupees);
        Assert.Equal(TimeSpan.FromSeconds(30), config.Orders.EntryFillTimeout);
        Assert.Equal(75, config.Orders.LotSizes["NIFTY"]);   // keys are not case sensitive
        Assert.Equal(20, config.Orders.LotSizes["SENSEX"]);
        Assert.Equal(0.25m, config.Paper.SlippagePercent);
    }

    [Fact]
    public void Alerts_only_mode_never_exits_on_the_kill_switch_and_labels_orders_off()
    {
        OrbConfiguration config = Valid();

        Assert.Equal(OrbBot.Core.Settings.ExecutionMode.AlertsOnly, config.Live.Mode);
        Assert.False(config.Live.ExitOnKillSwitch);
        Assert.Equal("off", config.Live.OrdersLabel);
    }

    [Fact]
    public void The_paper_bot_can_be_assembled_and_the_alerts_only_bot_too()
    {
        _h.WriteFullCalendar();
        foreach (string mode in new[] { "Paper", "AlertsOnly" })
        {
            using LiveApp app = LiveCompositionRoot.Create(Valid(LiveConfig.Json(_h, mode: mode)), NullLoggerFactory.Instance, _h.Clock, new StringWriter(), new CompositionOverrides(Telegram: new ScriptedTelegram())).Value!;
            Assert.IsType(mode == "Paper" ? typeof(OrbBot.Application.Execution.OrderExecutionGateway) : typeof(OrbBot.Application.Execution.NoExecutionGateway), app.Gateway);
        }
    }

    [Fact]
    public void A_complete_configuration_is_read_with_the_documented_defaults_filled_in()
    {
        OrbConfiguration config = Valid();

        Assert.Equal(["Telegram", "Console"], config.Channels);
        Assert.Equal("Fyers", config.Live.DataProviderName);
        Assert.Equal((TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), 3), (config.Live.CandleCloseBuffer, config.Live.CandleRetryWindow, config.Live.PricePollInterval, config.Live.StaleFeedAfter, config.Live.ApiFailureAlertThreshold));
        Assert.Equal(new TimeOnly(15, 20), config.Live.SummaryTime);
        Assert.Equal(424242, config.Telegram.ChatId);
        Assert.False(config.OpenBrowser);
        Assert.EndsWith("journal.db", config.JournalPath, StringComparison.Ordinal);
    }

    [Fact]
    public void Paths_have_safe_defaults_when_not_configured()
    {
        string minimal = $$"""{ "Notifications": { "Channels": ["Console"] }, "Fyers": { "AppId": "a", "SecretKey": "s" } }""";

        OrbConfiguration config = Valid(minimal);

        Assert.Equal(Path.Combine("data", "journal.db"), config.JournalPath);
        Assert.Equal(Path.Combine("config", "holidays.json"), config.CalendarPath);
        Assert.Equal("STOP", config.StopFilePath);
        Assert.Equal("keys", config.KeyDirectory);
        Assert.True(config.OpenBrowser);
    }

    [Fact]
    public void Timing_values_are_read_from_the_Timing_section()
    {
        OrbConfiguration config = Valid(LiveConfig.Json(_h, extra: ", \"Timing\": { \"PricePollSeconds\": 10, \"CandleRetrySeconds\": 20, \"ApiFailureAlertThreshold\": 5, \"SummaryTime\": \"15:25\" }"));

        Assert.Equal((TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), 5, new TimeOnly(15, 25)), (config.Live.PricePollInterval, config.Live.CandleRetryWindow, config.Live.ApiFailureAlertThreshold, config.Live.SummaryTime));
    }

    [Theory]
    [InlineData(", \"Timing\": { \"PricePollSeconds\": \"fast\" }", "Timing:PricePollSeconds")]
    [InlineData(", \"Timing\": { \"PricePollSeconds\": 0 }", "PricePollInterval must be positive")]
    [InlineData(", \"Timing\": { \"ApiFailureAlertThreshold\": \"x\" }", "Timing:ApiFailureAlertThreshold")]
    [InlineData(", \"Timing\": { \"SummaryTime\": \"3pm\" }", "Timing:SummaryTime")]
    [InlineData(", \"Orb\": { \"EntryCutoff\": \"nope\" }", "Orb:EntryCutoff")]
    public void A_bad_value_is_named(string extra, string fragment)
    {
        LoadResult<OrbConfiguration> read = OrbConfigurationReader.Read(Config(LiveConfig.Json(_h, extra: extra)));

        Assert.False(read.IsSuccess);
        Assert.Contains(read.Errors, e => e.Contains(fragment, StringComparison.Ordinal));
    }

    [Fact]
    public void An_unknown_notification_channel_is_named()
    {
        LoadResult<OrbConfiguration> read = OrbConfigurationReader.Read(Config(LiveConfig.Json(_h, channels: "\"Console\", \"Email\"")));

        Assert.Contains(read.Errors, e => e.Contains("'Email'", StringComparison.Ordinal));
    }

    [Fact]
    public void A_redirect_that_is_not_on_this_machine_is_refused()
    {
        string json = LiveConfig.Json(_h).Replace("http://127.0.0.1:5005/callback", "http://example.com/callback", StringComparison.Ordinal);

        LoadResult<OrbConfiguration> read = OrbConfigurationReader.Read(Config(json));

        Assert.Contains(read.Errors, e => e.Contains("loopback", StringComparison.Ordinal));
    }

    [Fact]
    public void A_chat_id_that_is_not_a_number_is_reported()
    {
        string json = LiveConfig.Json(_h).Replace("\"ChatId\": \"424242\"", "\"ChatId\": \"me\"", StringComparison.Ordinal);

        LoadResult<OrbConfiguration> read = OrbConfigurationReader.Read(Config(json));

        Assert.Contains(read.Errors, e => e.Contains("Telegram:ChatId", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_a_holiday_calendar_the_bot_cannot_be_assembled()
    {
        OrbConfiguration config = Valid();

        LoadResult<LiveApp> app = LiveCompositionRoot.Create(config, NullLoggerFactory.Instance, _h.Clock, new StringWriter());

        Assert.False(app.IsSuccess);
        Assert.Contains("holidays.example.json", Assert.Single(app.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public async Task On_a_holiday_the_assembled_bot_runs_silently_and_only_the_journal_notes_it()
    {
        File.WriteAllText(_h.CalendarPath, """{ "NSE": { "2026": { "holidays": ["2026-12-22"] } }, "BSE": { "2026": { "holidays": ["2026-12-22"] } } }""");
        var telegram = new ScriptedTelegram();
        var console = new StringWriter();
        using LiveApp app = LiveCompositionRoot.Create(Valid(), NullLoggerFactory.Instance, _h.Clock, console, new CompositionOverrides(Telegram: telegram)).Value!;

        await app.Session.RunDayAsync(new DateOnly(2026, 12, 22), CancellationToken.None);

        Assert.Empty(telegram.Sent);
        Assert.Empty(console.ToString());
        using var journal = new SqliteTradeJournal(Path.Combine(_h.Root, "data", "journal.db"));
        Assert.Equal(JournalKind.NotTradingDay, Assert.Single(await journal.ReadDayAsync(new DateOnly(2026, 12, 22), CancellationToken.None)).Kind);
    }

    [Fact]
    public async Task Telegram_commands_flow_through_the_owner_only_check_into_the_real_handlers()
    {
        _h.WriteFullCalendar();
        var telegram = new ScriptedTelegram();
        telegram.Poll(
            new TelegramUpdate(1, 999, 1, "/stop"),         // a stranger: ignored
            new TelegramUpdate(2, 424242, 2, "/status"),    // the owner
            new TelegramUpdate(3, 424242, 3, "/stop"));
        using var stop = new CancellationTokenSource();
        telegram.Stop = stop;
        using LiveApp app = LiveCompositionRoot.Create(Valid(), NullLoggerFactory.Instance, _h.Clock, new StringWriter(), new CompositionOverrides(Telegram: telegram)).Value!;

        await app.Commands.RunAsync(app.CommandSource!, stop.Token);

        Assert.Equal(
            [(424242L, "No trading day is running yet."), (424242L, "Kill switch on: no new entries. Send /resume to allow entries again before the cutoff.")],
            telegram.Sent);
        using var journal = new SqliteTradeJournal(Path.Combine(_h.Root, "data", "journal.db"));
        IReadOnlyList<JournalEntry> entries = await journal.ReadDayAsync(new DateOnly(2026, 12, 23), CancellationToken.None);
        Assert.Single(entries, e => e.Kind == JournalKind.KillSwitch);   // one /stop, from the owner; the stranger's did nothing
    }

    [Fact]
    public void Without_a_Telegram_channel_there_is_no_command_source()
    {
        _h.WriteFullCalendar();
        using LiveApp app = LiveCompositionRoot.Create(Valid(LiveConfig.Json(_h, channels: "\"Console\"")), NullLoggerFactory.Instance, _h.Clock, new StringWriter()).Value!;

        Assert.Null(app.CommandSource);
    }
}
