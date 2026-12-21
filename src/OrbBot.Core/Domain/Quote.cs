namespace OrbBot.Core.Domain;

/// <summary>A price snapshot for an instrument.</summary>
/// <param name="Instrument">The instrument quoted.</param>
/// <param name="LastTradedPrice">The last traded price.</param>
/// <param name="Time">When the price was observed (IST).</param>
/// <param name="Delta">Option delta, when the provider supplies one.</param>
public sealed record Quote(InstrumentRef Instrument, decimal LastTradedPrice, DateTimeOffset Time, decimal? Delta = null);
