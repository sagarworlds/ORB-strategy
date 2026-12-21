namespace OrbBot.Core.Settings;

/// <summary>What happens to a direction after its signal was skipped by the risk filter.</summary>
public enum AfterSkipPolicy
{
    /// <summary>The direction re-arms only after a 5-minute close back inside the range; then a fresh signal can form.</summary>
    RearmAfterCloseInside,
}
