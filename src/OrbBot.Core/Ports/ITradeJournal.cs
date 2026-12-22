using OrbBot.Core.Domain;

namespace OrbBot.Core.Ports;

/// <summary>What a journal entry records.</summary>
public enum JournalKind
{
    /// <summary>The bot started a day.</summary>
    DayStarted,

    /// <summary>The day is a weekend, holiday or special session.</summary>
    NotTradingDay,

    /// <summary>An opening range was fixed.</summary>
    RangeFixed,

    /// <summary>A signal passed the filter and is the day's trade.</summary>
    SignalAccepted,

    /// <summary>A signal was skipped by the risk filter.</summary>
    SignalSkipped,

    /// <summary>A signal lost to another underlying on the same close.</summary>
    SignalSuperseded,

    /// <summary>A signal completed before the bot was ready, so it was not traded.</summary>
    SignalMissed,

    /// <summary>The engine refused a candle.</summary>
    CandleRejected,

    /// <summary>A candle did not arrive in time and its check was skipped.</summary>
    CandleLate,

    /// <summary>A trade was opened (alerted).</summary>
    TradeOpened,

    /// <summary>All or part of a trade exited.</summary>
    ExitRecorded,

    /// <summary>A trade's stop moved.</summary>
    StopMoved,

    /// <summary>A trade fully closed.</summary>
    TradeClosed,

    /// <summary>A message was delivered.</summary>
    AlertSent,

    /// <summary>A message could not be delivered after retries.</summary>
    AlertFailed,

    /// <summary>The entry window closed without a trade.</summary>
    NoTrade,

    /// <summary>The kill switch fired or was reset.</summary>
    KillSwitch,

    /// <summary>Something needs attention.</summary>
    Warning,

    /// <summary>An error with context.</summary>
    Error,

    /// <summary>The end-of-day summary.</summary>
    DaySummary,

    /// <summary>An order action: placed, filled, refused, cancelled or skipped.</summary>
    OrderEvent,

    /// <summary>A paper trade closed, with its rupee result.</summary>
    PaperTradeClosed,

    /// <summary>A real trade closed, with its rupee result.</summary>
    LiveTradeClosed,

    /// <summary>An order about to be sent. Written first, so an order is never sent again just because its answer was lost.</summary>
    OrderIntent,

    /// <summary>The option price and delta a protective stop is worked out from.</summary>
    ProtectionBasis,
}

/// <summary>One journal row.</summary>
/// <param name="Day">The trading date.</param>
/// <param name="At">When it was recorded (IST).</param>
/// <param name="Kind">What it records.</param>
/// <param name="Key">A unique key that makes the entry idempotent; null for entries that may repeat.</param>
/// <param name="Summary">A short human-readable line. Never contains a secret.</param>
/// <param name="PayloadJson">Structured detail as JSON; null when the summary says it all.</param>
public sealed record JournalEntry(DateOnly Day, DateTimeOffset At, JournalKind Kind, string? Key, string Summary, string? PayloadJson = null);

/// <summary>
/// The append-only record of every range, signal, skip, trade, alert and error. It is also how a restart knows what was
/// already done, so nothing is alerted or entered twice.
/// </summary>
public interface ITradeJournal
{
    /// <summary>Adds an entry.</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True when added; false when an entry with the same key already exists, in which case nothing changes.</returns>
    /// <exception cref="JournalException">The journal could not be written.</exception>
    Task<bool> AppendAsync(JournalEntry entry, CancellationToken ct);

    /// <summary>Checks whether a key is already recorded.</summary>
    /// <param name="key">The key.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True when an entry with that key exists.</returns>
    Task<bool> HasKeyAsync(string key, CancellationToken ct);

    /// <summary>Reads one day's entries in the order they were added.</summary>
    /// <param name="day">The trading date.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The entries.</returns>
    Task<IReadOnlyList<JournalEntry>> ReadDayAsync(DateOnly day, CancellationToken ct);

    /// <summary>Reads one kind of entry across a month, in date order.</summary>
    /// <param name="month">The month.</param>
    /// <param name="kind">The kind.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The entries.</returns>
    Task<IReadOnlyList<JournalEntry>> ReadMonthAsync(MonthRef month, JournalKind kind, CancellationToken ct);
}

/// <summary>The journal could not be read or written. Without it the bot cannot promise "no duplicate alerts", so this is serious.</summary>
public sealed class JournalException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The cause.</param>
    public JournalException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
