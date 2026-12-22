namespace OrbBot.Core.Domain;

/// <summary>Buy or sell. The bot only ever buys to open and sells to close.</summary>
public enum OrderSide
{
    /// <summary>Buy.</summary>
    Buy,

    /// <summary>Sell.</summary>
    Sell,
}

/// <summary>How an order is priced.</summary>
public enum OrderType
{
    /// <summary>Fill at the best available price.</summary>
    Market,

    /// <summary>Fill only at the limit price or better.</summary>
    Limit,

    /// <summary>Rest at the broker until the price reaches the trigger, then become a limit order. Used for the protective stop.</summary>
    StopLimit,
}

/// <summary>The product class of an order. Everything here is intraday and must be flat by the time exit.</summary>
public enum ProductType
{
    /// <summary>Intraday (margin) product.</summary>
    Intraday,
}

/// <summary>What became of an order.</summary>
public enum OrderStatus
{
    /// <summary>Filled in full.</summary>
    Filled,

    /// <summary>The executor refused it, for example no price or no position to sell.</summary>
    Rejected,

    /// <summary>A limit order did not fill within its timeout and was cancelled.</summary>
    Unfilled,

    /// <summary>Cancelled by request.</summary>
    Cancelled,

    /// <summary>Accepted and resting at the broker, such as a protective stop that has not triggered.</summary>
    Working,

    /// <summary>
    /// The executor cannot tell what became of the order, for example the connection dropped after it was sent. It may or may
    /// not exist at the broker, so it is never sent again and no further order is placed until the owner has checked.
    /// </summary>
    Unknown,
}

/// <summary>
/// A canonical order. Adapters map it to broker values; nothing broker-specific appears here.
/// </summary>
/// <param name="Contract">The option contract, with the lot size from the catalog.</param>
/// <param name="Side">Buy or sell.</param>
/// <param name="Lots">Quantity in lots.</param>
/// <param name="Type">Market or limit.</param>
/// <param name="LimitPrice">The limit price; required for a limit order.</param>
/// <param name="Product">The product class.</param>
/// <param name="ClientOrderId">Built from date, underlying and signal. An executor never acts on the same id twice.</param>
/// <param name="FillTimeout">How long a limit order may rest before it is cancelled.</param>
/// <param name="TriggerPrice">The trigger price; required for a stop-limit order.</param>
public sealed record OrderRequest(
    Contract Contract,
    OrderSide Side,
    int Lots,
    OrderType Type,
    decimal? LimitPrice,
    ProductType Product,
    string ClientOrderId,
    TimeSpan FillTimeout,
    decimal? TriggerPrice = null);

/// <summary>The outcome of an order.</summary>
/// <param name="ClientOrderId">The id the bot gave it.</param>
/// <param name="BrokerOrderId">The executor's id for it.</param>
/// <param name="Status">What became of it.</param>
/// <param name="FillPrice">The price per unit it filled at; null unless filled.</param>
/// <param name="FilledLots">Lots filled.</param>
/// <param name="Message">A plain-language note, such as why it was refused.</param>
/// <param name="IsDuplicate">True when the id had been used before and this is the original outcome handed back, not a new order.</param>
public sealed record OrderResult(
    string ClientOrderId,
    string BrokerOrderId,
    OrderStatus Status,
    decimal? FillPrice,
    int FilledLots,
    string Message,
    bool IsDuplicate = false);

/// <summary>An open position.</summary>
/// <param name="Contract">The contract held.</param>
/// <param name="Lots">Lots held, always positive: the bot only buys to open.</param>
/// <param name="AveragePrice">The average entry price per unit.</param>
public sealed record Position(Contract Contract, int Lots, decimal AveragePrice);
