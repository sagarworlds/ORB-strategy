namespace OrbBot.Application.Execution;

/// <summary>Order settings (spec sections 8 and 9). Rupee limits of 0 mean "no limit".</summary>
public sealed record ExecutionOptions
{
    /// <summary>Gets the most the owner will lose on one trade, in rupees; 0 means no limit.</summary>
    public decimal MaxLossPerTradeRupees { get; init; }

    /// <summary>Gets the most the owner will lose in a day, in rupees; 0 means no limit. With one trade a day it limits that trade too.</summary>
    public decimal MaxDailyLossRupees { get; init; }

    /// <summary>Gets how far above the last price an entry limit is set, in percent, so the order is marketable but bounded.</summary>
    public decimal EntryLimitBufferPercent { get; init; } = 0.5m;

    /// <summary>Gets how long an entry order may rest before it is cancelled.</summary>
    public TimeSpan EntryFillTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Gets how long after a signal an entry order may still be placed. After a restart, an order placed much later would be a
    /// different trade from the one that was alerted, so it is not placed.
    /// </summary>
    public TimeSpan MaxEntryDelay { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Gets the round-trip cost of a trade (brokerage, taxes, charges), in rupees. Used as the sizing buffer and deducted from paper results.</summary>
    public decimal CostPerTradeRupees { get; init; }

    /// <summary>
    /// Gets lot sizes the owner supplies, by underlying code, for when the instrument catalog cannot give one. The catalog always
    /// wins; this is a fallback that goes stale when an exchange changes a lot size, so it is warned about.
    /// </summary>
    public IReadOnlyDictionary<string, int> LotSizes { get; init; } = new Dictionary<string, int>();

    /// <summary>Gets the option tick size the owner supplies when the catalog cannot give one; 0 means unknown (prices round to the paisa).</summary>
    public decimal OptionTickSize { get; init; }

    /// <summary>Gets whether a real order also gets a broker-side stop on the option, as a safety net if the bot dies (spec section 8). Live only.</summary>
    public bool ProtectiveStop { get; init; } = true;

    /// <summary>
    /// Gets how far below the estimated option price at the stop the protective stop triggers, in percent. It is the owner's
    /// choice and has no default: too small and it fires before the index stop, too large and it protects little.
    /// </summary>
    public decimal? ProtectiveStopBufferPercent { get; init; }

    /// <summary>
    /// Gets how far below its trigger the protective stop's limit sits, in percent. Also the owner's choice with no default:
    /// options take no stop-market orders, so a fall faster than this leaves the order unfilled.
    /// </summary>
    public decimal? ProtectiveStopLimitPercent { get; init; }

    /// <summary>Gets the most orders per second (spec section 8).</summary>
    public int MaxOrdersPerSecond { get; init; } = 10;

    /// <summary>Checks the options.</summary>
    /// <returns>Every problem found; empty when usable.</returns>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (MaxLossPerTradeRupees < 0 || MaxDailyLossRupees < 0 || CostPerTradeRupees < 0)
        {
            errors.Add("Execution: MaxLossPerTradeRupees, MaxDailyLossRupees and CostPerTradeRupees must not be negative.");
        }

        if (EntryLimitBufferPercent is < 0 or >= 100)
        {
            errors.Add("Execution:EntryLimitBufferPercent must be from 0 up to (not including) 100.");
        }

        if (EntryFillTimeout <= TimeSpan.Zero)
        {
            errors.Add("Execution:EntryFillTimeoutSeconds must be positive.");
        }

        if (MaxOrdersPerSecond is < 1 or > 10)
        {
            errors.Add("Execution: at most 10 orders a second are allowed; retail algos above that need exchange registration.");
        }

        if (ProtectiveStopBufferPercent is < 0 or >= 100 || ProtectiveStopLimitPercent is < 0 or >= 100)
        {
            errors.Add("Execution:ProtectiveStopBufferPercent and ProtectiveStopLimitPercent must be from 0 up to (not including) 100.");
        }

        if (OptionTickSize < 0)
        {
            errors.Add("Execution:OptionTickSize must not be negative.");
        }

        foreach ((string code, int lot) in LotSizes.Where(l => l.Value < 1))
        {
            errors.Add($"Execution:LotSizes:{code} must be at least 1.");
        }

        return errors;
    }
}
