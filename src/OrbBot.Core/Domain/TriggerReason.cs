namespace OrbBot.Core.Domain;

/// <summary>Why a signal completed.</summary>
public enum TriggerReason
{
    /// <summary>The configured number of consecutive 5-minute closes beyond the range (path a).</summary>
    FiveMinuteConfirmation,

    /// <summary>A 15-minute candle closed beyond the range (path b).</summary>
    FifteenMinuteClose,
}
