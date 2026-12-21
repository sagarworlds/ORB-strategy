namespace OrbBot.Core.Domain;

/// <summary>The kind of tradable or observable instrument.</summary>
public enum InstrumentKind
{
    /// <summary>A spot index such as NIFTY 50 or SENSEX.</summary>
    Index,

    /// <summary>A futures contract, such as front-month crude oil.</summary>
    Future,

    /// <summary>An option contract.</summary>
    Option,
}
