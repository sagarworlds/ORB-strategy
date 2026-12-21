namespace OrbBot.Core.Engines;

/// <summary>The outcome of picking a strike. A missing strike is an expected outcome, not an exception.</summary>
public abstract record StrikeSelection;

/// <summary>A strike was found.</summary>
/// <param name="Strike">The selected strike price.</param>
public sealed record StrikeSelected(decimal Strike) : StrikeSelection;

/// <summary>The listed strikes do not reach the requested depth.</summary>
/// <param name="Reason">What was missing, for the journal and the alert.</param>
public sealed record StrikeUnavailable(string Reason) : StrikeSelection;
