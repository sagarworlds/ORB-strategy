using OrbBot.Core.Domain;

namespace OrbBot.Application.Live;

/// <summary>The option chosen for a signal and what is known about its price. Missing pieces say why, so the alert can say so.</summary>
/// <param name="Option">The selected option, or null when none could be selected.</param>
/// <param name="Contract">Its lot size and tick size, when the catalog had them.</param>
/// <param name="Estimates">Approximate premiums, when its price was available.</param>
/// <param name="Unavailable">Why a piece is missing; null when everything was found.</param>
public sealed record OptionPlan(InstrumentRef? Option, Contract? Contract, PremiumEstimates? Estimates, string? Unavailable);

/// <summary>A finished trade, as the daily summary needs it.</summary>
/// <param name="Underlying">The underlying code.</param>
/// <param name="Direction">The trade direction.</param>
/// <param name="FinalReason">Why the last lots exited.</param>
/// <param name="ResultInR">The lot-weighted result in R.</param>
public sealed record ClosedTrade(string Underlying, Direction Direction, ExitReason FinalReason, decimal ResultInR);

/// <summary>The month's results so far.</summary>
/// <param name="Trades">Closed trades.</param>
/// <param name="Wins">Trades above 0R.</param>
/// <param name="Losses">Trades at or below 0R.</param>
/// <param name="TotalR">Sum of results in R.</param>
public sealed record MonthSummary(int Trades, int Wins, int Losses, decimal TotalR);
