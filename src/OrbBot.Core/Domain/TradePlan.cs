namespace OrbBot.Core.Domain;

/// <summary>Everything needed to alert on, and later place, one trade.</summary>
/// <param name="Signal">The signal being traded.</param>
/// <param name="Option">The option contract selected from the catalog.</param>
/// <param name="Lots">Number of lots.</param>
/// <param name="Estimates">Approximate premiums for the alert.</param>
public sealed record TradePlan(Signal Signal, Contract Option, int Lots, PremiumEstimates Estimates);
