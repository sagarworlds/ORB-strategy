namespace OrbBot.Core.Engines;

/// <summary>Where the day stands.</summary>
public enum DayStatus
{
    /// <summary>None of the watched exchanges trades today; the bot stays silent.</summary>
    NotTradingDay,

    /// <summary>Waiting for a signal.</summary>
    Watching,

    /// <summary>A trade was taken and is open.</summary>
    TradeOpen,

    /// <summary>The entry window closed without a trade.</summary>
    NoTrade,

    /// <summary>The day's trade has exited; the day is over.</summary>
    Completed,

    /// <summary>A signal completed before the bot was ready, so it was not traded and the day is over.</summary>
    Missed,
}
