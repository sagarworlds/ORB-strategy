namespace OrbBot.Core.Domain;

/// <summary>The side of a breakout. The bot buys a call on an upside break and a put on a downside break.</summary>
public enum Direction
{
    /// <summary>Price broke above the opening range high; buy a CE.</summary>
    Upside,

    /// <summary>Price broke below the opening range low; buy a PE.</summary>
    Downside,
}

/// <summary>Helpers that map a <see cref="Direction"/> to the values derived from it.</summary>
public static class DirectionExtensions
{
    /// <summary>Gets +1 for an upside trade and -1 for a downside trade.</summary>
    /// <param name="direction">The breakout direction.</param>
    /// <returns>The sign to multiply index moves by so a favourable move is positive.</returns>
    public static int Sign(this Direction direction) => direction == Direction.Upside ? 1 : -1;

    /// <summary>Gets the option right bought for a direction.</summary>
    /// <param name="direction">The breakout direction.</param>
    /// <returns><see cref="OptionRight.Call"/> for upside, <see cref="OptionRight.Put"/> for downside.</returns>
    public static OptionRight OptionRight(this Direction direction) =>
        direction == Direction.Upside ? Domain.OptionRight.Call : Domain.OptionRight.Put;

    /// <summary>Gets the opposite direction.</summary>
    /// <param name="direction">The breakout direction.</param>
    /// <returns>The other direction.</returns>
    public static Direction Opposite(this Direction direction) =>
        direction == Direction.Upside ? Direction.Downside : Direction.Upside;
}
