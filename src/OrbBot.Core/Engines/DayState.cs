using System.Collections.Immutable;
using OrbBot.Core.Domain;

namespace OrbBot.Core.Engines;

/// <summary>The whole day: per-underlying signal state, the trade budget and the day's status.</summary>
/// <param name="Date">The IST trading date.</param>
/// <param name="Status">Where the day stands.</param>
/// <param name="Budget">Trades allowed and used.</param>
/// <param name="Order">Underlyings in the order they are evaluated at a shared close: the tie-break first.</param>
/// <param name="Underlyings">Signal state per watched underlying.</param>
/// <param name="TradedUnderlying">The underlying that took the day's trade, once there is one.</param>
public sealed record DayState(
    DateOnly Date,
    DayStatus Status,
    DayBudget Budget,
    IReadOnlyList<Underlying> Order,
    ImmutableDictionary<Underlying, UnderlyingState> Underlyings,
    Underlying? TradedUnderlying);
