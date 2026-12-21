namespace OrbBot.Core.Domain;

/// <summary>
/// The canonical key for any instrument inside the core: an underlying plus, for derivatives, the
/// expiry, strike and right. Adapters translate it to broker symbols; the core never sees those.
/// </summary>
public sealed record InstrumentRef
{
    /// <summary>Creates a reference and checks that the fields fit the kind.</summary>
    /// <param name="underlying">The underlying this instrument belongs to.</param>
    /// <param name="kind">Index, future or option.</param>
    /// <param name="expiry">Required for futures and options, forbidden for an index.</param>
    /// <param name="strike">Required (and positive) for options, forbidden otherwise.</param>
    /// <param name="right">Required for options, forbidden otherwise.</param>
    /// <exception cref="ArgumentException">The fields do not fit the kind.</exception>
    public InstrumentRef(
        Underlying underlying,
        InstrumentKind kind,
        DateOnly? expiry = null,
        decimal? strike = null,
        OptionRight? right = null)
    {
        ArgumentNullException.ThrowIfNull(underlying);

        switch (kind)
        {
            case InstrumentKind.Index when expiry is not null || strike is not null || right is not null:
                throw new ArgumentException("An index has no expiry, strike or right.", nameof(kind));
            case InstrumentKind.Future when expiry is null || strike is not null || right is not null:
                throw new ArgumentException("A future needs an expiry and has no strike or right.", nameof(kind));
            case InstrumentKind.Option when expiry is null || strike is null || right is null || strike <= 0:
                throw new ArgumentException("An option needs an expiry, a positive strike and a right.", nameof(kind));
        }

        Underlying = underlying;
        Kind = kind;
        Expiry = expiry;
        Strike = strike;
        Right = right;
    }

    /// <summary>Gets the underlying.</summary>
    public Underlying Underlying { get; }

    /// <summary>Gets the instrument kind.</summary>
    public InstrumentKind Kind { get; }

    /// <summary>Gets the expiry, for futures and options.</summary>
    public DateOnly? Expiry { get; }

    /// <summary>Gets the strike, for options.</summary>
    public decimal? Strike { get; }

    /// <summary>Gets the option right, for options.</summary>
    public OptionRight? Right { get; }

    /// <summary>Creates the reference for an underlying's spot index.</summary>
    /// <param name="underlying">An index underlying.</param>
    /// <returns>The index reference.</returns>
    public static InstrumentRef Spot(Underlying underlying) => new(underlying, InstrumentKind.Index);

    /// <summary>Creates the reference for an option on an underlying.</summary>
    /// <param name="underlying">The underlying.</param>
    /// <param name="expiry">The option expiry.</param>
    /// <param name="strike">The strike price.</param>
    /// <param name="right">Call or put.</param>
    /// <returns>The option reference.</returns>
    public static InstrumentRef Option(Underlying underlying, DateOnly expiry, decimal strike, OptionRight right) =>
        new(underlying, InstrumentKind.Option, expiry, strike, right);
}
