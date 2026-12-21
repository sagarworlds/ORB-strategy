namespace OrbBot.Core.Settings;

/// <summary>How a trade exits on the upside (spec section 3.6).</summary>
public enum ExitMode
{
    /// <summary>Exit the whole position as soon as the index trades at or beyond T1. The default.</summary>
    BookAtT1,

    /// <summary>Exit half the lots at T1 and trail the stop; needs at least 2 lots. Off by default.</summary>
    Runners,
}
