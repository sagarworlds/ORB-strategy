namespace OrbBot.Core.Domain;

/// <summary>An exchange that lists the instruments the bot watches or trades.</summary>
public enum Exchange
{
    /// <summary>National Stock Exchange of India.</summary>
    Nse,

    /// <summary>BSE (formerly Bombay Stock Exchange).</summary>
    Bse,

    /// <summary>Multi Commodity Exchange of India.</summary>
    Mcx,
}
