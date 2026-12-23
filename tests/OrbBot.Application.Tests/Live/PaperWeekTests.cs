using OrbBot.Application.Execution;
using OrbBot.Application.Live;
using OrbBot.Application.Tests.Fakes;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;

namespace OrbBot.Application.Tests.Live;

/// <summary>
/// Phase 4's acceptance test (spec section 11): over a full week the paper orders match the alerts one to one in the journal,
/// and the weekly summary goes out once, on the last trading day.
/// </summary>
public sealed class PaperWeekTests
{
    private static readonly DateOnly Monday = new(2026, 12, 14);

    private static LiveHarness Day(InMemoryJournal journal, int dayOffset, bool signal, Func<DateTimeOffset, decimal>? price = null)
    {
        DateOnly date = Monday.AddDays(dayOffset);
        IReadOnlyDictionary<string, decimal>? closes = signal ? LiveDay.SignalAt0940() : null;
        Func<DateTimeOffset, decimal> index = price ?? LiveDay.StepsOn(date);
        var h = new LiveHarness(LiveDay.Nifty(closes, on: date), index, options: PaperTradingTests.Paper(), date: date, journal: journal);
        PaperTradingTests.OptionFollowsIndex(h, index);
        return h;
    }

    [Fact]
    public async Task Over_a_week_every_alert_has_exactly_one_paper_order_and_the_weekly_summary_goes_out_once_on_Friday()
    {
        var journal = new InMemoryJournal();
        LiveHarness[] week =
        [
            Day(journal, 0, signal: true, LiveDay.StepsOn(Monday, ("10:22", 25_960m))),     // Mon: T1 win
            Day(journal, 1, signal: false),                                                  // Tue: no signal
            Day(journal, 2, signal: true, LiveDay.StepsOn(Monday.AddDays(2), ("09:58", 25_840m))), // Wed: stopped out
            Day(journal, 3, signal: true, LiveDay.StepsOn(Monday.AddDays(3), ("11:00", 25_960m))), // Thu: T1 win
            Day(journal, 4, signal: false),                                                  // Fri: no signal
        ];

        foreach (LiveHarness h in week)
        {
            await h.RunDayAsync();
        }

        Notification[] sent = week.SelectMany(h => h.Notifier.Sent).ToArray();
        JournalEntry[] orders = journal.Of(JournalKind.OrderEvent).Where(e => e.PayloadJson is not null).ToArray();
        OrderEventPayload[] payloads = orders.Select(e => JournalJson.Deserialize<OrderEventPayload>(e.PayloadJson!)).ToArray();

        // One alert, one buy: the same day, in the same order.
        int alerts = sent.Count(n => n.Kind == NotificationKind.Signal);
        Assert.Equal(3, alerts);
        OrderEventPayload[] buys = payloads.Where(o => o.Side == OrderSide.Buy).ToArray();
        Assert.Equal(
            ["ORB-20261214-NIFTY-0940-BUY", "ORB-20261216-NIFTY-0940-BUY", "ORB-20261217-NIFTY-0940-BUY"],
            buys.Select(o => o.ClientOrderId).ToArray());
        Assert.Equal(journal.Of(JournalKind.TradeOpened).Select(e => e.Day), buys.Select(b => DateOnly.ParseExact(b.ClientOrderId.Split('-')[1], "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture)));

        // Every position that was opened was closed, once.
        Assert.Equal(3, payloads.Count(o => o.Side == OrderSide.Sell));
        Assert.Equal(3, journal.Of(JournalKind.PaperTradeClosed).Count());
        Assert.Equal(journal.Of(JournalKind.TradeClosed).Select(e => e.Day), journal.Of(JournalKind.PaperTradeClosed).Select(e => e.Day));

        // Results, worked out by hand: win 36.90 x 75 = 2,767.50; the stop sells at 142.75 for 40.70 x 75 = -3,052.50.
        decimal[] nets = journal.Of(JournalKind.PaperTradeClosed).Select(e => JournalJson.Deserialize<RupeeResult>(e.PayloadJson!).NetRupees).ToArray();
        Assert.Equal([2_767.50m, -3_052.50m, 2_767.50m], nets);

        // The weekly summary: once, on Friday only, after that day's own summary.
        string[] summaries = sent.Where(n => n.Kind == NotificationKind.Summary).Select(n => n.Text).ToArray();
        Assert.Equal(6, summaries.Length);   // five daily summaries and one weekly
        string weekly = summaries[^1];
        Assert.Equal(
            "Week 51 (Mon 14 Dec to Fri 18 Dec) · 3 trades · 2 W / 1 L · +1.0R\n"
            + "Paper: 3 trades · +Rs 2,483 net (gross +Rs 2,483, costs Rs 0)",
            weekly);
        Assert.Single(summaries, s => s.StartsWith("Week ", StringComparison.Ordinal));
        Assert.Single(journal.All, e => e.Key == "weekly:2026-W51");
        Assert.All(week[..4], h => Assert.DoesNotContain(h.Notifier.Sent, n => n.Text.StartsWith("Week ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_holiday_Friday_moves_the_weekly_summary_to_Thursday()
    {
        var journal = new InMemoryJournal();
        var friday = new DateOnly(2026, 12, 18);
        var calendar = new FixedCalendar(friday);
        LiveHarness thursday = Day(journal, 3, signal: true, LiveDay.StepsOn(Monday.AddDays(3), ("10:22", 25_960m)));

        await thursday.RunDayAsync(thursday.NewSession(calendar));

        string weekly = Assert.Single(thursday.Texts(NotificationKind.Summary), s => s.StartsWith("Week ", StringComparison.Ordinal));
        Assert.Contains("1 trade · 1 W / 0 L · +1.0R", weekly, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_restart_after_the_weekly_summary_does_not_send_it_again()
    {
        var journal = new InMemoryJournal();
        LiveHarness friday = Day(journal, 4, signal: false);
        await friday.RunDayAsync();
        int weeklyBefore = friday.Texts(NotificationKind.Summary).Count(s => s.StartsWith("Week ", StringComparison.Ordinal));

        await friday.RunDayAsync(friday.NewSession());

        Assert.Equal(1, weeklyBefore);
        Assert.Equal(1, friday.Texts(NotificationKind.Summary).Count(s => s.StartsWith("Week ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task In_alerts_only_mode_the_weekly_summary_has_no_rupee_line()
    {
        var journal = new InMemoryJournal();
        var h = new LiveHarness(LiveDay.Nifty(LiveDay.SignalAt0940(), on: Monday.AddDays(4)), LiveDay.StepsOn(Monday.AddDays(4), ("10:22", 25_960m)), options: PaperTradingTests.Paper(mode: ExecutionMode.AlertsOnly), date: Monday.AddDays(4), journal: journal);

        await h.RunDayAsync();

        string weekly = Assert.Single(h.Texts(NotificationKind.Summary), s => s.StartsWith("Week ", StringComparison.Ordinal));
        Assert.Equal("Week 51 (Mon 14 Dec to Fri 18 Dec) · 1 trade · 1 W / 0 L · +1.0R", weekly);
    }
}
