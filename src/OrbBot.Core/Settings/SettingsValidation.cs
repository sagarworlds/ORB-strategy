namespace OrbBot.Core.Settings;

/// <summary>The outcome of validating settings: a list of actionable errors, empty when the settings are valid.</summary>
/// <param name="Errors">One message per problem, naming the setting and the fix.</param>
public sealed record SettingsValidation(IReadOnlyList<string> Errors)
{
    /// <summary>Gets whether the settings passed every check.</summary>
    public bool IsValid => Errors.Count == 0;
}
