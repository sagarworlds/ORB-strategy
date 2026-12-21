using OrbBot.Core.Settings;

namespace OrbBot.Core.Domain;

/// <summary>The state of one trade from entry to its last exit. Immutable; the exit engine returns new copies.</summary>
public sealed record TradeState
{
    private TradeState(Signal signal, int lots, ExitMode mode, decimal stopLevel, IReadOnlyList<ExitFill> fills, bool t1Reached, bool t2Reached)
    {
        Signal = signal;
        Lots = lots;
        Mode = mode;
        StopLevel = stopLevel;
        Fills = fills;
        T1Reached = t1Reached;
        T2Reached = t2Reached;
    }

    /// <summary>Gets the signal being traded.</summary>
    public Signal Signal { get; }

    /// <summary>Gets the lots entered.</summary>
    public int Lots { get; }

    /// <summary>Gets the exit mode in force for this trade.</summary>
    public ExitMode Mode { get; }

    /// <summary>Gets the current stop level; it moves in <see cref="ExitMode.Runners"/> mode.</summary>
    public decimal StopLevel { get; }

    /// <summary>Gets the exits so far, in order.</summary>
    public IReadOnlyList<ExitFill> Fills { get; }

    /// <summary>Gets whether T1 has traded (Runners mode).</summary>
    public bool T1Reached { get; }

    /// <summary>Gets whether T2 has traded (Runners mode).</summary>
    public bool T2Reached { get; }

    /// <summary>Gets the lots still open.</summary>
    public int RemainingLots => Lots - Fills.Sum(f => f.Lots);

    /// <summary>Gets whether any lots remain open.</summary>
    public bool IsOpen => RemainingLots > 0;

    /// <summary>
    /// Gets the lot-weighted result in R once the trade is fully closed; null while any lots are open.
    /// </summary>
    public decimal? ResultInR =>
        IsOpen ? null : Fills.Sum(f => f.ResultInR * f.Lots) / Lots;

    /// <summary>Opens a trade at the signal's entry.</summary>
    /// <param name="signal">The accepted signal.</param>
    /// <param name="lots">Lots entered; Runners mode needs at least 2.</param>
    /// <param name="mode">The exit mode.</param>
    /// <returns>The new open trade.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Lots is below 1, or below 2 in Runners mode.</exception>
    public static TradeState Open(Signal signal, int lots, ExitMode mode)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentOutOfRangeException.ThrowIfLessThan(lots, 1);
        if (mode == ExitMode.Runners)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(lots, 2);
        }

        return new TradeState(signal, lots, mode, signal.Levels.Stop, [], false, false);
    }

    /// <summary>Returns a copy with a new stop level, remembering which target caused the move.</summary>
    /// <param name="newStop">The new stop.</param>
    /// <param name="t1Reached">Whether T1 has traded.</param>
    /// <param name="t2Reached">Whether T2 has traded.</param>
    /// <returns>The updated state.</returns>
    public TradeState WithStop(decimal newStop, bool t1Reached, bool t2Reached) =>
        new(Signal, Lots, Mode, newStop, Fills, t1Reached, t2Reached);

    /// <summary>Returns a copy with one more exit recorded.</summary>
    /// <param name="fill">The exit.</param>
    /// <returns>The updated state.</returns>
    public TradeState WithFill(ExitFill fill)
    {
        ArgumentNullException.ThrowIfNull(fill);
        return new TradeState(Signal, Lots, Mode, StopLevel, [.. Fills, fill], T1Reached, T2Reached);
    }


    /// <inheritdoc />
    public bool Equals(TradeState? other) =>
        other is not null
        && Signal == other.Signal
        && Lots == other.Lots
        && Mode == other.Mode
        && StopLevel == other.StopLevel
        && T1Reached == other.T1Reached
        && T2Reached == other.T2Reached
        && Sequence.Equal(Fills, other.Fills);

    /// <inheritdoc />
    public override int GetHashCode() =>
        HashCode.Combine(Signal, Lots, Mode, StopLevel, T1Reached, T2Reached, Sequence.Hash(Fills));
}
