using Microsoft.Extensions.Logging.Abstractions;
using OrbBot.Application.Live;
using OrbBot.Core.Ports;
using OrbBot.Core.Time;

namespace OrbBot.Application.Tests.Live;

/// <summary>Alerts are keyed so a restart never repeats one, retried so a hiccup does not lose one, and never block the day.</summary>
public sealed class AlertServiceTests
{
    private readonly JumpingClock _clock = new(Ist.At(LiveDay.Date, new TimeOnly(9, 0)));
    private readonly InMemoryJournal _journal = new();
    private readonly RecordingNotifier _notifier;

    public AlertServiceTests()
    {
        _notifier = new RecordingNotifier(_clock);
    }

    private AlertService Create() => new(_notifier, new JournalWriter(_journal, _clock), _clock, new LiveOptions(), NullLogger<AlertService>.Instance);

    private Task Run(Task task) => _clock.RunAsync(task);

    [Fact]
    public async Task A_keyed_message_is_sent_once_even_by_a_second_instance_after_a_restart()
    {
        var message = new Notification(NotificationKind.Range, "range");
        bool first = false, second = false;

        await Run(Task.Run(async () => first = await Create().SendOnceAsync(LiveDay.Date, "range:NIFTY", message, CancellationToken.None)));
        await Run(Task.Run(async () => second = await Create().SendOnceAsync(LiveDay.Date, "range:NIFTY", message, CancellationToken.None)));

        Assert.True(first);
        Assert.False(second);
        Assert.Single(_notifier.Sent);
        Assert.Single(_journal.Of(JournalKind.AlertSent));
    }

    [Fact]
    public async Task A_message_that_failed_is_not_marked_sent_so_a_later_try_can_deliver_it()
    {
        var message = new Notification(NotificationKind.Signal, "signal");
        _notifier.FailNext(3);

        await Run(Task.Run(async () => await Create().SendOnceAsync(LiveDay.Date, "signal", message, CancellationToken.None)));
        Assert.Empty(_notifier.Sent);
        Assert.Single(_journal.Of(JournalKind.AlertFailed));

        await Run(Task.Run(async () => await Create().SendOnceAsync(LiveDay.Date, "signal", message, CancellationToken.None)));
        Assert.Single(_notifier.Sent);
    }

    [Fact]
    public async Task Retries_wait_between_attempts()
    {
        _notifier.FailNext(2);
        DateTimeOffset start = _clock.GetUtcNow();

        await Run(Task.Run(async () => await Create().SendAsync(LiveDay.Date, new Notification(NotificationKind.Info, "hi"), CancellationToken.None)));

        Assert.Equal(start + TimeSpan.FromSeconds(4), _notifier.Times.Single());   // two waits of 2 s
    }

    [Fact]
    public async Task The_journal_never_holds_the_text_of_a_message_that_failed_because_it_may_carry_a_login_link()
    {
        _notifier.FailNext(3);

        await Run(Task.Run(async () => await Create().SendAsync(LiveDay.Date, new Notification(NotificationKind.LoginNeeded, "Fyers login needed for today: https://x/?code=SECRET"), CancellationToken.None)));

        JournalEntry failed = Assert.Single(_journal.Of(JournalKind.AlertFailed));
        Assert.DoesNotContain("SECRET", failed.Summary, StringComparison.Ordinal);
        Assert.Null(failed.PayloadJson);
    }

    [Fact]
    public async Task Cancellation_is_not_swallowed_as_a_delivery_failure()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        _notifier.FailNext(1);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Create().SendAsync(LiveDay.Date, new Notification(NotificationKind.Info, "x"), cancel.Token));
    }
}
