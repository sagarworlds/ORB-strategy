using OrbBot.Core.Domain;
using OrbBot.Core.Engines;

namespace OrbBot.Application.Live;

/// <summary>One underlying's state, as the status command shows it.</summary>
/// <param name="Code">The underlying code.</param>
/// <param name="Range">The opening range, once fixed.</param>
/// <param name="Up">Upside count and arming.</param>
/// <param name="Down">Downside count and arming.</param>
public sealed record UnderlyingSnapshot(string Code, OpeningRange? Range, DirectionState Up, DirectionState Down);

/// <summary>A point-in-time copy of the day, safe to read from the command task.</summary>
/// <param name="Date">The trading date.</param>
/// <param name="Status">The day's status.</param>
/// <param name="Halted">True while the kill switch holds entries off.</param>
/// <param name="Underlyings">Per-underlying state.</param>
/// <param name="Trade">The open or last trade, if any.</param>
public sealed record SessionSnapshotData(DateOnly Date, DayStatus Status, bool Halted, IReadOnlyList<UnderlyingSnapshot> Underlyings, TradeState? Trade);

/// <summary>Holds the latest <see cref="SessionSnapshotData"/>; the session writes it, the command task reads it.</summary>
public sealed class SessionSnapshot
{
    private SessionSnapshotData? _current;

    /// <summary>Gets the latest snapshot, or null before the day starts.</summary>
    public SessionSnapshotData? Current => Volatile.Read(ref _current);

    /// <summary>Replaces the snapshot.</summary>
    /// <param name="data">The new snapshot.</param>
    public void Update(SessionSnapshotData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Volatile.Write(ref _current, data);
    }
}
