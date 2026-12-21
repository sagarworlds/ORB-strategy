namespace OrbBot.Application.Backtesting;

/// <summary>
/// Inputs for the optional rupee estimate. It is only an estimate: option P&amp;L is approximated as index points
/// times delta times lot size, ignoring gamma, time decay, spreads and slippage.
/// </summary>
/// <param name="LotSize">Units per lot.</param>
/// <param name="CostPerTrade">Brokerage, taxes and charges per round trip, in rupees.</param>
public sealed record RupeeModel(int LotSize, decimal CostPerTrade);
