using OrbBot.Core.Domain;

namespace OrbBot.Core.Settings;

/// <summary>An underlying and whether the bot watches it.</summary>
/// <param name="Underlying">The underlying.</param>
/// <param name="Enabled">True when the bot watches it.</param>
public sealed record UnderlyingSetting(Underlying Underlying, bool Enabled = true);
