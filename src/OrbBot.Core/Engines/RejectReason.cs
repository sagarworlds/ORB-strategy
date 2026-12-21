namespace OrbBot.Core.Engines;

/// <summary>Why a candle was refused instead of evaluated.</summary>
public enum RejectReason
{
    /// <summary>The candle failed the consistency checks in <see cref="Domain.CandleValidator"/>.</summary>
    InvalidCandle,

    /// <summary>The candle belongs to an underlying the bot is not watching today.</summary>
    UnknownUnderlying,

    /// <summary>The candle is not on the underlying's signal instrument (for example an option chart).</summary>
    WrongInstrument,

    /// <summary>The candle is from another trading day.</summary>
    WrongDay,

    /// <summary>The candle is a duplicate of, or older than, one already processed.</summary>
    OutOfOrder,

    /// <summary>The opening range is not known, so the candle cannot be evaluated.</summary>
    RangeUnavailable,
}
