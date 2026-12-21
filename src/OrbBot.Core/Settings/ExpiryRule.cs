namespace OrbBot.Core.Settings;

/// <summary>Which option expiry to trade.</summary>
public enum ExpiryRule
{
    /// <summary>The nearest weekly expiry listed on the trade date, even if it expires that day.</summary>
    NearestWeekly,
}
