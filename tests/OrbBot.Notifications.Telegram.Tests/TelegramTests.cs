using Microsoft.Extensions.Logging.Abstractions;
using OrbBot.Core.Ports;

namespace OrbBot.Notifications.Telegram.Tests;

/// <summary>A scripted Telegram: no network, no token.</summary>
internal sealed class FakeTelegramApi : ITelegramApi
{
    private readonly Queue<Func<IReadOnlyList<TelegramUpdate>>> _polls = new();

    public List<(long ChatId, string Text)> Sent { get; } = [];

    public List<(long ChatId, int MessageId)> Deleted { get; } = [];

    public List<long> PollOffsets { get; } = [];

    public bool FailSend { get; set; }

    public bool FailDelete { get; set; }

    public CancellationTokenSource? StopWhenEmpty { get; set; }

    public void Poll(params TelegramUpdate[] updates) => _polls.Enqueue(() => updates);

    public void PollFails() => _polls.Enqueue(() => throw new TelegramApiException("network down"));

    public Task SendMessageAsync(long chatId, string text, CancellationToken ct)
    {
        if (FailSend)
        {
            throw new TelegramApiException("send failed");
        }

        Sent.Add((chatId, text));
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<TelegramUpdate>> GetUpdatesAsync(long offset, int timeoutSeconds, CancellationToken ct)
    {
        PollOffsets.Add(offset);
        if (_polls.Count == 0)
        {
            StopWhenEmpty?.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<TelegramUpdate>>([]);
        }

        return Task.FromResult(_polls.Dequeue()());
    }

    public Task DeleteMessageAsync(long chatId, int messageId, CancellationToken ct)
    {
        if (FailDelete)
        {
            throw new TelegramApiException("delete failed");
        }

        Deleted.Add((chatId, messageId));
        return Task.CompletedTask;
    }
}

/// <summary>Command parsing, the owner-only rule, delivery and secret handling of the Telegram channel.</summary>
public sealed class TelegramTests
{
    private const long Owner = 424242;
    private const long Stranger = 999;

    private static readonly TelegramOptions Options = new() { BotToken = "123:SECRET-TOKEN", ChatId = Owner };

    private static TelegramUpdate From(long chat, string? text, long id = 1, int message = 10) => new(id, chat, message, text);

    private static async Task<List<UserCommand>> ReadAll(FakeTelegramApi api)
    {
        using var stop = new CancellationTokenSource();
        api.StopWhenEmpty = stop;
        var source = new TelegramCommandSource(api, Options, TimeProvider.System, NullLogger<TelegramCommandSource>.Instance, TimeSpan.Zero);
        var commands = new List<UserCommand>();
        await foreach (UserCommand command in source.ReadAsync(stop.Token))
        {
            commands.Add(command);
        }

        return commands;
    }

    [Theory]
    [InlineData("/status")]
    [InlineData("/STATUS")]
    [InlineData("  /status  ")]
    [InlineData("/status@MyOrbBot")]
    public void Status_is_recognised_in_every_spelling(string text)
    {
        Assert.IsType<StatusCommand>(TelegramCommandParser.Parse(text).Command);
    }

    [Fact]
    public void Stop_and_resume_are_recognised()
    {
        Assert.IsType<StopCommand>(TelegramCommandParser.Parse("/stop").Command);
        Assert.IsType<ResumeCommand>(TelegramCommandParser.Parse("/resume").Command);
    }

    [Fact]
    public void Login_carries_the_pasted_url_untouched()
    {
        ParsedMessage parsed = TelegramCommandParser.Parse("/login http://127.0.0.1:5005/callback?auth_code=abc&state=xyz");

        Assert.Equal("http://127.0.0.1:5005/callback?auth_code=abc&state=xyz", Assert.IsType<LoginCommand>(parsed.Command).Payload);
        Assert.Null(parsed.Reply);
    }

    [Fact]
    public void Login_without_a_url_says_how_to_use_it()
    {
        ParsedMessage parsed = TelegramCommandParser.Parse("/login");

        Assert.Null(parsed.Command);
        Assert.Contains("followed by the URL", parsed.Reply, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_command_gets_the_help_text_and_plain_chatter_gets_nothing()
    {
        Assert.Equal(TelegramCommandParser.Help, TelegramCommandParser.Parse("/buy").Reply);
        Assert.Equal(new ParsedMessage(null, null), TelegramCommandParser.Parse("good morning"));
        Assert.Equal(new ParsedMessage(null, null), TelegramCommandParser.Parse(null));
        Assert.Equal(new ParsedMessage(null, null), TelegramCommandParser.Parse("   "));
    }

    [Fact]
    public async Task Commands_from_the_owner_come_through_in_order()
    {
        var api = new FakeTelegramApi();
        api.Poll(From(Owner, "/status", 1), From(Owner, "/stop", 2));
        api.Poll(From(Owner, "/resume", 3));

        List<UserCommand> commands = await ReadAll(api);

        Assert.Equal([typeof(StatusCommand), typeof(StopCommand), typeof(ResumeCommand)], commands.Select(c => c.GetType()));
    }

    [Fact]
    public async Task Messages_from_any_other_chat_are_ignored_with_no_reply()
    {
        var api = new FakeTelegramApi();
        api.Poll(From(Stranger, "/stop", 1), From(Stranger, "/login http://x?code=1", 2), From(Stranger, "/unknown", 3));

        List<UserCommand> commands = await ReadAll(api);

        Assert.Empty(commands);
        Assert.Empty(api.Sent);
        Assert.Empty(api.Deleted);
    }

    [Fact]
    public async Task A_stranger_between_the_owners_messages_changes_nothing()
    {
        var api = new FakeTelegramApi();
        api.Poll(From(Owner, "/status", 1), From(Stranger, "/stop", 2), From(Owner, "/resume", 3));

        List<UserCommand> commands = await ReadAll(api);

        Assert.Equal([typeof(StatusCommand), typeof(ResumeCommand)], commands.Select(c => c.GetType()));
    }

    [Fact]
    public async Task Updates_are_acknowledged_so_none_is_read_twice()
    {
        var api = new FakeTelegramApi();
        api.Poll(From(Owner, "/status", 7), From(Owner, "/stop", 9));

        await ReadAll(api);

        Assert.Equal([0L, 10L], api.PollOffsets.Take(2));
    }

    [Fact]
    public async Task The_login_message_is_deleted_once_read_because_it_holds_a_one_time_code()
    {
        var api = new FakeTelegramApi();
        api.Poll(From(Owner, "/login http://x?auth_code=1", 1, message: 55));

        List<UserCommand> commands = await ReadAll(api);

        Assert.IsType<LoginCommand>(Assert.Single(commands));
        Assert.Equal((Owner, 55), Assert.Single(api.Deleted));
    }

    [Fact]
    public async Task A_login_still_works_when_the_message_cannot_be_deleted()
    {
        var api = new FakeTelegramApi { FailDelete = true };
        api.Poll(From(Owner, "/login http://x?auth_code=1"));

        Assert.IsType<LoginCommand>(Assert.Single(await ReadAll(api)));
    }

    [Fact]
    public async Task Usage_help_is_sent_back_to_the_owner_only()
    {
        var api = new FakeTelegramApi();
        api.Poll(From(Owner, "/buy", 1), From(Owner, "/login", 2));

        List<UserCommand> commands = await ReadAll(api);

        Assert.Empty(commands);
        Assert.Equal([Owner, Owner], api.Sent.Select(s => s.ChatId));
        Assert.Equal(TelegramCommandParser.Help, api.Sent[0].Text);
    }

    [Fact]
    public async Task A_failed_poll_is_retried_and_later_commands_still_arrive()
    {
        var api = new FakeTelegramApi();
        api.PollFails();
        api.PollFails();
        api.Poll(From(Owner, "/status", 1));

        Assert.IsType<StatusCommand>(Assert.Single(await ReadAll(api)));
    }

    [Fact]
    public async Task A_help_reply_that_cannot_be_sent_does_not_stop_reading()
    {
        var api = new FakeTelegramApi { FailSend = true };
        api.Poll(From(Owner, "/buy", 1), From(Owner, "/status", 2));

        Assert.IsType<StatusCommand>(Assert.Single(await ReadAll(api)));
    }

    [Fact]
    public async Task The_notifier_sends_only_to_the_configured_chat()
    {
        var api = new FakeTelegramApi();

        await new TelegramNotifier(api, Options).SendAsync(new Notification(NotificationKind.Signal, "hello"), CancellationToken.None);

        Assert.Equal((Owner, "hello"), Assert.Single(api.Sent));
    }

    [Fact]
    public async Task A_message_too_long_for_Telegram_is_cut_not_refused()
    {
        var api = new FakeTelegramApi();

        await new TelegramNotifier(api, Options).SendAsync(new Notification(NotificationKind.Info, new string('x', 5000)), CancellationToken.None);

        Assert.True(api.Sent.Single().Text.Length <= 4001);
    }

    [Fact]
    public async Task A_send_failure_becomes_a_notification_failure_without_the_token()
    {
        var api = new FakeTelegramApi { FailSend = true };

        NotificationException ex = await Assert.ThrowsAsync<NotificationException>(() =>
            new TelegramNotifier(api, Options).SendAsync(new Notification(NotificationKind.Info, "x"), CancellationToken.None));

        Assert.DoesNotContain("SECRET-TOKEN", ex.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Options_report_what_is_missing_and_never_print_the_token()
    {
        Assert.Equal(2, new TelegramOptions().Validate().Count);
        Assert.Empty(Options.Validate());
        Assert.DoesNotContain("SECRET-TOKEN", Options.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("424242", Options.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("424242", true, 424242L)]
    [InlineData("-1001234567890", true, -1001234567890L)]
    [InlineData("abc", false, 0L)]
    [InlineData("", false, 0L)]
    public void The_chat_id_is_read_from_configuration_text(string text, bool ok, long expected)
    {
        Assert.Equal(ok, TelegramOptions.TryParseChatId(text, out long id));
        Assert.Equal(expected, id);
    }
}
