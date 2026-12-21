using OrbBot.Core.Domain;

namespace OrbBot.Core.Ports;

/// <summary>Tells the bot which days an exchange trades. Implementations load the data once; queries do no I/O.</summary>
public interface ITradingCalendar
{
    /// <summary>Checks whether an exchange has a normal trading session on a date.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="tradeDate">The IST calendar date.</param>
    /// <returns>
    /// False on weekends, exchange holidays and special sessions such as Muhurat trading, which the bot skips.
    /// </returns>
    bool IsTradingDay(Exchange exchange, DateOnly tradeDate);
}
