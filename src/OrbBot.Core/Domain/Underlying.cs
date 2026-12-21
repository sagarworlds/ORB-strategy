namespace OrbBot.Core.Domain;

/// <summary>
/// An underlying the bot trades, described in exchange terms. Brokers map it to their own symbols
/// inside their adapters; nothing broker-specific lives here.
/// </summary>
/// <param name="Code">Exchange-neutral code such as <c>NIFTY</c>, <c>SENSEX</c> or <c>CRUDEOIL</c>.</param>
/// <param name="Exchange">The exchange that publishes the signal instrument.</param>
/// <param name="SignalInstrument">The kind of instrument whose chart carries the signals (index spot or futures).</param>
public sealed record Underlying(string Code, Exchange Exchange, InstrumentKind SignalInstrument)
{
    /// <summary>NIFTY 50 on NSE, read on the spot index.</summary>
    public static Underlying Nifty { get; } = new("NIFTY", Exchange.Nse, InstrumentKind.Index);

    /// <summary>SENSEX on BSE, read on the spot index.</summary>
    public static Underlying Sensex { get; } = new("SENSEX", Exchange.Bse, InstrumentKind.Index);

    /// <inheritdoc />
    public override string ToString() => Code;
}
