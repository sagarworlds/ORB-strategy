using OrbBot.Application.Live;
using OrbBot.Core.Ports;
using OrbBot.Core.Time;

namespace OrbBot.Application.Tests.Live;

/// <summary>Spec section 7.2: /status, /stop, /resume and /login, answered through the notifier.</summary>
public sealed class CommandProcessorTests
{
    private static DateTimeOffset At(string hm) => Ist.At(LiveDay.Date, TimeOnly.Parse(hm, System.Globalization.CultureInfo.InvariantCulture));

    private static (LiveHarness Harness, CommandProcessor Processor) Create(string now)
    {
        var h = new LiveHarness(LiveDay.Nifty(), startAt: now);
        _ = h.NewSession();   // builds the gate the processor wakes
        return (h, h.NewCommands());
    }

    [Fact]
    public async Task Status_before_the_day_starts_says_so()
    {
        (LiveHarness h, CommandProcessor processor) = Create("08:50");

        await processor.HandleAsync(new StatusCommand(), CancellationToken.None);

        Assert.Equal("No trading day is running yet.", Assert.Single(h.Texts(NotificationKind.Info)));
    }

    [Fact]
    public async Task Stop_turns_the_kill_switch_on_and_journals_it()
    {
        (LiveHarness h, CommandProcessor processor) = Create("09:50");

        await processor.HandleAsync(new StopCommand(), CancellationToken.None);

        Assert.True(h.Kill.IsTriggered);
        Assert.Contains("Kill switch on", Assert.Single(h.Texts(NotificationKind.Info)), StringComparison.Ordinal);
        Assert.Single(h.Journal.Of(JournalKind.KillSwitch));
    }

    [Fact]
    public async Task Resume_before_the_cutoff_turns_it_off()
    {
        (LiveHarness h, CommandProcessor processor) = Create("09:50");
        h.Kill.Trigger("test");

        await processor.HandleAsync(new ResumeCommand(), CancellationToken.None);

        Assert.False(h.Kill.IsTriggered);
        Assert.Contains("Kill switch off", Assert.Single(h.Texts(NotificationKind.Info)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resume_after_the_cutoff_is_refused()
    {
        (LiveHarness h, CommandProcessor processor) = Create("14:01");
        h.Kill.Trigger("test");

        await processor.HandleAsync(new ResumeCommand(), CancellationToken.None);

        Assert.True(h.Kill.IsTriggered);
        Assert.Equal("Too late to resume: the entry window closed at 14:00.", Assert.Single(h.Texts(NotificationKind.Info)));
    }

    [Fact]
    public async Task Resume_with_a_STOP_file_still_present_says_to_delete_it()
    {
        (LiveHarness h, CommandProcessor processor) = Create("09:50");
        h.Kill.Trigger("test");
        h.Kill.StopFilePresent = true;

        await processor.HandleAsync(new ResumeCommand(), CancellationToken.None);

        Assert.True(h.Kill.IsTriggered);
        Assert.Contains("STOP file", Assert.Single(h.Texts(NotificationKind.Info)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Login_with_a_good_code_finishes_the_login()
    {
        (LiveHarness h, CommandProcessor processor) = Create("09:00");
        h.Sessions[0].ReadyFrom = At("23:00");

        await processor.HandleAsync(new LoginCommand("good-code"), CancellationToken.None);

        Assert.Equal("Fyers login done.", Assert.Single(h.Texts(NotificationKind.Info)));
        Assert.True(h.Sessions[0].LoginCompleted);
    }

    [Fact]
    public async Task Login_with_a_bad_code_says_it_failed_and_never_echoes_the_payload()
    {
        (LiveHarness h, CommandProcessor processor) = Create("09:00");
        h.Sessions[0].ReadyFrom = At("23:00");

        await processor.HandleAsync(new LoginCommand("secret-redirect-url"), CancellationToken.None);

        string reply = Assert.Single(h.Texts(NotificationKind.Info));
        Assert.Contains("login failed", reply, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-redirect-url", reply, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Login_when_none_is_needed_says_so()
    {
        (LiveHarness h, CommandProcessor processor) = Create("09:00");

        await processor.HandleAsync(new LoginCommand("good-code"), CancellationToken.None);

        Assert.Equal("No broker login is needed right now.", Assert.Single(h.Texts(NotificationKind.Info)));
    }

    [Fact]
    public async Task A_reply_that_cannot_be_delivered_does_not_stop_the_command_loop()
    {
        (LiveHarness h, CommandProcessor processor) = Create("09:50");
        h.Notifier.FailNext(1);

        await processor.HandleAsync(new StatusCommand(), CancellationToken.None);
        await processor.HandleAsync(new StatusCommand(), CancellationToken.None);

        Assert.Single(h.Texts(NotificationKind.Info));
    }

    [Fact]
    public async Task A_login_from_the_phone_wakes_the_waiting_session_straight_away()
    {
        // Checks happen every 2 minutes from 08:55 (09:39, 09:41 ...). A login at 09:40:30 must not wait for 09:41.
        var h = new LiveHarness(LiveDay.Nifty(LiveDay.SignalAt0940()), startAt: "08:55");
        h.Sessions[0].ReadyFrom = At("23:00");
        LiveSession session = h.NewSession();
        CommandProcessor processor = h.NewCommands();
        Task day = session.RunDayAsync(LiveDay.Date, CancellationToken.None);

        await h.Clock.RunUntilAsync(day, At("09:40").AddSeconds(30));
        await processor.HandleAsync(new LoginCommand("good-code"), CancellationToken.None);

        // The wake is an event, not a timer. Give the session real time to react while the clock stands still; if time
        // moved first, the next poll would be what woke it and this test could not tell the difference.
        for (int i = 0; i < 500 && !h.Notifier.Sent.Exists(m => m.Kind == NotificationKind.Range); i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(At("09:40").AddSeconds(30), h.Clock.GetUtcNow());
        await h.Clock.RunAsync(day);

        int rangeIndex = h.Notifier.Sent.FindIndex(m => m.Kind == NotificationKind.Range);
        Assert.Equal(At("09:40").AddSeconds(30), h.Notifier.Times[rangeIndex]);   // caught up the moment the login completed
        Assert.Single(h.Texts(NotificationKind.LoginNeeded));
    }
}
