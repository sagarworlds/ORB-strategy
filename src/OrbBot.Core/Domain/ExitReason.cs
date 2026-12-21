namespace OrbBot.Core.Domain;

/// <summary>Why a position (or part of it) was closed.</summary>
public enum ExitReason
{
    /// <summary>The index traded at or beyond the stop.</summary>
    Stop,

    /// <summary>The index reached the first target.</summary>
    T1,

    /// <summary>The index reached the second target (only closes a position in modes that hold past T2).</summary>
    T2,

    /// <summary>The index reached the third target.</summary>
    T3,

    /// <summary>The time exit was reached.</summary>
    Time,

    /// <summary>The kill switch fired.</summary>
    KillSwitch,

    /// <summary>The owner exited by hand.</summary>
    Manual,
}
