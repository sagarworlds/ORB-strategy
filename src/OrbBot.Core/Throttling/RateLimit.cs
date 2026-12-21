namespace OrbBot.Core.Throttling;

/// <summary>A cap on calls: at most <see cref="Calls"/> in any span of <see cref="Window"/>.</summary>
/// <param name="Calls">The most calls allowed in a window.</param>
/// <param name="Window">The length of the window.</param>
public sealed record RateLimit(int Calls, TimeSpan Window);
