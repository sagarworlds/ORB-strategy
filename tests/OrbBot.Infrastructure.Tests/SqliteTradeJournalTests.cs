using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Time;
using OrbBot.Infrastructure.Journal;

namespace OrbBot.Infrastructure.Tests;

/// <summary>The journal is how a restart knows what was already done, so its guarantees are tested on a real file.</summary>
public sealed class SqliteTradeJournalTests : IDisposable
{
    private static readonly DateOnly Day = new(2026, 12, 22);
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private SqliteTradeJournal Open() => new(_folder.File("data/journal.db"));

    private static JournalEntry Entry(JournalKind kind, string? key = null, string summary = "s", DateOnly? day = null, string? payload = null) =>
        new(day ?? Day, Ist.At(day ?? Day, new TimeOnly(9, 40)), kind, key, summary, payload);

    [Fact]
    public async Task The_folder_and_file_are_created_on_first_use()
    {
        using SqliteTradeJournal journal = Open();

        await journal.AppendAsync(Entry(JournalKind.DayStarted), CancellationToken.None);

        Assert.True(File.Exists(_folder.File("data/journal.db")));
    }

    [Fact]
    public async Task Entries_come_back_in_the_order_they_were_added_with_every_field()
    {
        using SqliteTradeJournal journal = Open();
        await journal.AppendAsync(Entry(JournalKind.RangeFixed, "range:NIFTY", "first", payload: "{\"a\":1}"), CancellationToken.None);
        await journal.AppendAsync(Entry(JournalKind.SignalAccepted, null, "second"), CancellationToken.None);

        IReadOnlyList<JournalEntry> read = await journal.ReadDayAsync(Day, CancellationToken.None);

        Assert.Equal(["first", "second"], read.Select(e => e.Summary));
        Assert.Equal(new JournalEntry(Day, Ist.At(Day, new TimeOnly(9, 40)), JournalKind.RangeFixed, "range:NIFTY", "first", "{\"a\":1}"), read[0]);
        Assert.Null(read[1].Key);
        Assert.Null(read[1].PayloadJson);
        Assert.Equal(Ist.Offset, read[0].At.Offset);
    }

    [Fact]
    public async Task Adding_the_same_key_twice_changes_nothing_and_says_so()
    {
        using SqliteTradeJournal journal = Open();

        bool first = await journal.AppendAsync(Entry(JournalKind.AlertSent, "alert:signal", "one"), CancellationToken.None);
        bool second = await journal.AppendAsync(Entry(JournalKind.AlertSent, "alert:signal", "two"), CancellationToken.None);

        Assert.True(first);
        Assert.False(second);
        Assert.Equal("one", Assert.Single(await journal.ReadDayAsync(Day, CancellationToken.None)).Summary);
    }

    [Fact]
    public async Task Entries_without_a_key_may_repeat()
    {
        using SqliteTradeJournal journal = Open();

        await journal.AppendAsync(Entry(JournalKind.Warning), CancellationToken.None);
        await journal.AppendAsync(Entry(JournalKind.Warning), CancellationToken.None);

        Assert.Equal(2, (await journal.ReadDayAsync(Day, CancellationToken.None)).Count);
    }

    [Fact]
    public async Task A_key_can_be_looked_up()
    {
        using SqliteTradeJournal journal = Open();
        await journal.AppendAsync(Entry(JournalKind.TradeOpened, "trade:2026-12-22"), CancellationToken.None);

        Assert.True(await journal.HasKeyAsync("trade:2026-12-22", CancellationToken.None));
        Assert.False(await journal.HasKeyAsync("trade:2026-12-23", CancellationToken.None));
    }

    [Fact]
    public async Task What_was_written_survives_a_restart()
    {
        using (SqliteTradeJournal first = Open())
        {
            await first.AppendAsync(Entry(JournalKind.TradeOpened, "trade:2026-12-22", "opened"), CancellationToken.None);
        }

        using SqliteTradeJournal second = Open();

        Assert.True(await second.HasKeyAsync("trade:2026-12-22", CancellationToken.None));
        Assert.False(await second.AppendAsync(Entry(JournalKind.TradeOpened, "trade:2026-12-22"), CancellationToken.None));
        Assert.Equal("opened", Assert.Single(await second.ReadDayAsync(Day, CancellationToken.None)).Summary);
    }

    [Fact]
    public async Task A_day_only_returns_its_own_entries()
    {
        using SqliteTradeJournal journal = Open();
        await journal.AppendAsync(Entry(JournalKind.DayStarted, day: Day), CancellationToken.None);
        await journal.AppendAsync(Entry(JournalKind.DayStarted, day: Day.AddDays(1)), CancellationToken.None);

        Assert.Single(await journal.ReadDayAsync(Day, CancellationToken.None));
    }

    [Fact]
    public async Task A_month_returns_one_kind_in_date_order_and_stops_at_the_month_end()
    {
        using SqliteTradeJournal journal = Open();
        foreach ((DateOnly day, JournalKind kind) in new[]
        {
            (new DateOnly(2026, 11, 30), JournalKind.TradeClosed),
            (new DateOnly(2026, 12, 9), JournalKind.TradeClosed),
            (new DateOnly(2026, 12, 2), JournalKind.TradeClosed),
            (new DateOnly(2026, 12, 3), JournalKind.NoTrade),
            (new DateOnly(2026, 12, 31), JournalKind.TradeClosed),
            (new DateOnly(2027, 1, 1), JournalKind.TradeClosed),
        })
        {
            await journal.AppendAsync(Entry(kind, summary: day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), day: day), CancellationToken.None);
        }

        IReadOnlyList<JournalEntry> read = await journal.ReadMonthAsync(new MonthRef(2026, 12), JournalKind.TradeClosed, CancellationToken.None);

        Assert.Equal(["2026-12-02", "2026-12-09", "2026-12-31"], read.Select(e => e.Summary));
    }

    [Fact]
    public async Task Two_writers_racing_for_one_key_leave_exactly_one_entry()
    {
        using SqliteTradeJournal journal = Open();

        bool[] results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => journal.AppendAsync(Entry(JournalKind.AlertSent, "alert:race"), CancellationToken.None)));

        Assert.Single(results, r => r);
        Assert.Single(await journal.ReadDayAsync(Day, CancellationToken.None));
    }

    [Fact]
    public async Task A_journal_that_cannot_be_opened_says_what_is_wrong_and_why_it_matters()
    {
        string blocked = _folder.File("blocker");
        await File.WriteAllTextAsync(blocked, "a file where a folder is needed");
        using var journal = new SqliteTradeJournal(Path.Combine(blocked, "journal.db"));

        JournalException ex = await Assert.ThrowsAnyAsync<JournalException>(() => journal.AppendAsync(Entry(JournalKind.DayStarted), CancellationToken.None));

        Assert.Contains("duplicate alerts", ex.Message, StringComparison.Ordinal);
        Assert.Contains("journal.db", ex.Message, StringComparison.Ordinal);
    }
}
