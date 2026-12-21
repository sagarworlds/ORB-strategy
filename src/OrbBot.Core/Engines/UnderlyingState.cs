using OrbBot.Core.Domain;

namespace OrbBot.Core.Engines;

/// <summary>Everything the signal engine remembers about one underlying during one day.</summary>
/// <param name="Underlying">The underlying.</param>
/// <param name="Range">The opening range; null until the range candle has closed.</param>
/// <param name="Up">Upside counting and arming.</param>
/// <param name="Down">Downside counting and arming.</param>
/// <param name="LastFiveMinStart">Start of the last 5-minute candle processed, used to reject duplicates and detect gaps.</param>
/// <param name="LastFifteenMinStart">Start of the last 15-minute candle processed.</param>
public sealed record UnderlyingState(
    Underlying Underlying,
    OpeningRange? Range,
    DirectionState Up,
    DirectionState Down,
    DateTimeOffset? LastFiveMinStart,
    DateTimeOffset? LastFifteenMinStart)
{
    /// <summary>Creates the start-of-day state.</summary>
    /// <param name="underlying">The underlying.</param>
    /// <returns>A state with no range, nothing counted and both directions armed.</returns>
    public static UnderlyingState Initial(Underlying underlying) =>
        new(underlying, null, DirectionState.Initial, DirectionState.Initial, null, null);

    /// <summary>Gets the state of one direction.</summary>
    /// <param name="direction">The direction.</param>
    /// <returns>Its counting and arming state.</returns>
    public DirectionState Of(Direction direction) => direction == Direction.Upside ? Up : Down;

    /// <summary>Returns a copy with one direction replaced.</summary>
    /// <param name="direction">The direction to replace.</param>
    /// <param name="state">The new state for it.</param>
    /// <returns>The updated copy.</returns>
    public UnderlyingState With(Direction direction, DirectionState state) =>
        direction == Direction.Upside ? this with { Up = state } : this with { Down = state };
}
