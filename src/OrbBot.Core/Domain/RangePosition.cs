namespace OrbBot.Core.Domain;

/// <summary>Where a close sits relative to the opening range.</summary>
public enum RangePosition
{
    /// <summary>Close is strictly above the range high.</summary>
    Above,

    /// <summary>Close is strictly below the range low.</summary>
    Below,

    /// <summary>Close is between low and high, boundaries included.</summary>
    Inside,
}
