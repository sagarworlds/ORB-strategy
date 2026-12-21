namespace OrbBot.Core.Domain;

/// <summary>An instrument together with the trading terms the exchange lists for it.</summary>
/// <param name="Instrument">The canonical instrument.</param>
/// <param name="LotSize">Units per lot, from the instrument catalog (never hardcoded).</param>
/// <param name="TickSize">Minimum price increment, from the instrument catalog.</param>
public sealed record Contract(InstrumentRef Instrument, int LotSize, decimal TickSize);
