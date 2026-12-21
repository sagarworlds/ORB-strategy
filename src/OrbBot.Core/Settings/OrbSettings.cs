using OrbBot.Core.Domain;

namespace OrbBot.Core.Settings;

/// <summary>
/// Every tunable of the strategy in spec section 3. Defaults are the owner's rules. Check an instance with
/// <see cref="OrbSettingsValidator"/> at startup; the engines assume valid settings.
/// </summary>
public sealed record OrbSettings
{
    /// <summary>Gets the underlyings the bot may watch.</summary>
    public IReadOnlyList<UnderlyingSetting> Underlyings { get; init; } =
    [
        new UnderlyingSetting(Underlying.Nifty),
        new UnderlyingSetting(Underlying.Sensex),
    ];

    /// <summary>Gets the code of the underlying that wins when two signal on the same close.</summary>
    public string TieBreak { get; init; } = "NIFTY";

    /// <summary>Gets the start of the opening range candle (IST).</summary>
    public TimeOnly RangeStart { get; init; } = new(9, 15);

    /// <summary>Gets the end of the opening range candle (IST).</summary>
    public TimeOnly RangeEnd { get; init; } = new(9, 30);

    /// <summary>Gets how many consecutive 5-minute closes beyond the range complete a signal.</summary>
    public int ConfirmFiveMinCloses { get; init; } = 2;

    /// <summary>Gets whether a single 15-minute close beyond the range also completes a signal.</summary>
    public bool AllowFifteenMinClose { get; init; } = true;

    /// <summary>Gets the last close time at which a signal still counts (IST).</summary>
    public TimeOnly EntryCutoff { get; init; } = new(14, 0);

    /// <summary>Gets the time at which any open trade is exited (IST).</summary>
    public TimeOnly TimeExit { get; init; } = new(15, 15);

    /// <summary>Gets the skip limit: a signal is skipped when R exceeds this percentage of the entry level.</summary>
    public decimal SkipRiskPercent { get; init; } = 0.4m;

    /// <summary>Gets the re-arm policy after a skipped signal.</summary>
    public AfterSkipPolicy AfterSkip { get; init; } = AfterSkipPolicy.RearmAfterCloseInside;

    /// <summary>Gets the R multiples of T1, T2 and T3.</summary>
    public IReadOnlyList<decimal> TargetMultiples { get; init; } = [1m, 2m, 3m];

    /// <summary>Gets how trades exit.</summary>
    public ExitMode ExitMode { get; init; } = ExitMode.BookAtT1;

    /// <summary>Gets the maximum trades per day across all underlyings combined.</summary>
    public int MaxTradesPerDay { get; init; } = 1;

    /// <summary>Gets how many listed strikes in the money to buy (1 means ITM-1).</summary>
    public int ItmDepth { get; init; } = 1;

    /// <summary>Gets which expiry to trade.</summary>
    public ExpiryRule Expiry { get; init; } = ExpiryRule.NearestWeekly;

    /// <summary>Gets the delta used for premium estimates when the provider has none.</summary>
    public decimal DefaultDelta { get; init; } = 0.65m;
}
