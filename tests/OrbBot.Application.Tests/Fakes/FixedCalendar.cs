using OrbBot.Core.Domain;
using OrbBot.Core.Ports;

namespace OrbBot.Application.Tests.Fakes;

/// <summary>Weekdays trade except the listed holidays.</summary>
internal sealed class FixedCalendar(params DateOnly[] holidays) : ITradingCalendar
{
    public bool IsTradingDay(Exchange exchange, DateOnly tradeDate) =>
        tradeDate.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !holidays.Contains(tradeDate);
}
