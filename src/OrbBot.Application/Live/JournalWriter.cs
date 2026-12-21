using OrbBot.Core.Ports;
using OrbBot.Core.Time;

namespace OrbBot.Application.Live;

/// <summary>Writes journal entries stamped with the injected clock, so entries are deterministic under test.</summary>
public sealed class JournalWriter
{
    private readonly TimeProvider _clock;

    /// <summary>Creates a writer.</summary>
    /// <param name="journal">The journal.</param>
    /// <param name="clock">The clock.</param>
    public JournalWriter(ITradeJournal journal, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(clock);
        Journal = journal;
        _clock = clock;
    }

    /// <summary>Gets the journal being written.</summary>
    public ITradeJournal Journal { get; }

    /// <summary>Adds an entry.</summary>
    /// <param name="day">The trading date.</param>
    /// <param name="kind">What it records.</param>
    /// <param name="key">A unique key for idempotent entries; null otherwise.</param>
    /// <param name="summary">A short line. Never put a secret in it.</param>
    /// <param name="payload">Structured detail, serialized as JSON; null for none.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True when added; false when the key already existed.</returns>
    /// <exception cref="JournalException">The journal could not be written.</exception>
    public Task<bool> WriteAsync(DateOnly day, JournalKind kind, string? key, string summary, object? payload, CancellationToken ct) =>
        Journal.AppendAsync(
            new JournalEntry(day, Ist.ToIst(_clock.GetUtcNow()), kind, key, summary, payload is null ? null : JournalJson.Serialize(payload)),
            ct);
}
