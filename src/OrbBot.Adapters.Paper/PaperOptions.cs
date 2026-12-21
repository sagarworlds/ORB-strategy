namespace OrbBot.Adapters.Paper;

/// <summary>Settings for the simulated executor.</summary>
public sealed class PaperOptions
{
    /// <summary>
    /// Gets or sets how much worse than the last price a market order fills, in percent: a buy fills above it, a sell below it.
    /// The default is deliberately on the pessimistic side so paper results do not flatter the strategy.
    /// </summary>
    public decimal SlippagePercent { get; set; } = 0.5m;

    /// <summary>Gets or sets how often a resting limit order re-reads the price while it waits to become marketable.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Checks the options.</summary>
    /// <returns>Every problem found; empty when usable.</returns>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (SlippagePercent is < 0 or >= 100)
        {
            errors.Add("Paper:SlippagePercent must be from 0 up to (not including) 100.");
        }

        if (PollInterval <= TimeSpan.Zero)
        {
            errors.Add("Paper:PollInterval must be positive.");
        }

        return errors;
    }
}
