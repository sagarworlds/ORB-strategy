namespace OrbBot.Core.Engines;

/// <summary>The result of sizing a trade.</summary>
/// <param name="Lots">Lots to trade; 0 means skip the order.</param>
/// <param name="LossPerLot">The estimated loss per lot if the stop is hit, in rupees, including the cost buffer.</param>
/// <param name="CapRupees">The tightest rupee cap that applied; null when no cap is configured.</param>
public sealed record SizingResult(int Lots, decimal LossPerLot, decimal? CapRupees);

/// <summary>
/// Sizes a trade to the owner's rupee limits (spec section 8): lots = min(configured lots, floor(cap divided by the estimated
/// loss per lot at the stop)). The estimated loss per lot is delta x R x lot size plus a cost buffer. Pure.
/// </summary>
public static class LotSizer
{
    /// <summary>Sizes a trade.</summary>
    /// <param name="configuredLots">Lots the owner asked for.</param>
    /// <param name="maxLossPerTradeRupees">The most to lose on one trade; 0 means no limit.</param>
    /// <param name="maxDailyLossRupees">The most to lose in a day; 0 means no limit. With one trade a day it limits that trade too.</param>
    /// <param name="delta">The option delta, used to turn index points into option points; its sign is ignored.</param>
    /// <param name="riskPoints">R, the index distance from entry to the stop.</param>
    /// <param name="lotSize">Units per lot, from the instrument catalog.</param>
    /// <param name="costBufferRupees">Costs to allow for on a losing trade, in rupees per lot.</param>
    /// <returns>The lots to trade and how that was worked out.</returns>
    /// <exception cref="ArgumentOutOfRangeException">An input is out of range.</exception>
    public static SizingResult Size(int configuredLots, decimal maxLossPerTradeRupees, decimal maxDailyLossRupees, decimal delta, decimal riskPoints, int lotSize, decimal costBufferRupees)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(configuredLots, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(lotSize, 1);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(riskPoints);
        ArgumentOutOfRangeException.ThrowIfNegative(maxLossPerTradeRupees);
        ArgumentOutOfRangeException.ThrowIfNegative(maxDailyLossRupees);
        ArgumentOutOfRangeException.ThrowIfNegative(costBufferRupees);

        decimal lossPerLot = (Math.Abs(delta) * riskPoints * lotSize) + costBufferRupees;
        decimal[] caps = new[] { maxLossPerTradeRupees, maxDailyLossRupees }.Where(c => c > 0).ToArray();
        if (caps.Length == 0)
        {
            return new SizingResult(configuredLots, lossPerLot, null);
        }

        decimal cap = caps.Min();
        int affordable = (int)Math.Min(int.MaxValue, Math.Floor(cap / lossPerLot));
        return new SizingResult(Math.Min(configuredLots, affordable), lossPerLot, cap);
    }
}
