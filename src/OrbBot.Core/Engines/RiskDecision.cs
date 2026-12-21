namespace OrbBot.Core.Engines;

/// <summary>Why a signal was skipped.</summary>
public enum SkipReason
{
    /// <summary>R is more than the configured percentage of the entry level (spec section 3.4).</summary>
    RiskExceedsLimit,
}

/// <summary>The risk filter's verdict on a completed signal.</summary>
/// <param name="IsAccepted">True when the signal may be traded.</param>
/// <param name="Reason">The skip reason; null when accepted.</param>
/// <param name="Risk">R, in index points.</param>
/// <param name="Limit">The most R may be, in index points, for this entry level.</param>
public sealed record RiskDecision(bool IsAccepted, SkipReason? Reason, decimal Risk, decimal Limit);
