using OrbBot.Core.Domain;
using OrbBot.Core.Settings;

namespace OrbBot.Core.Engines;

/// <summary>Decides whether a completed signal is worth taking.</summary>
public interface IRiskFilter
{
    /// <summary>Evaluates a signal.</summary>
    /// <param name="signal">The completed signal.</param>
    /// <param name="settings">The strategy settings.</param>
    /// <returns>Accept, or skip with the reason.</returns>
    RiskDecision Evaluate(Signal signal, OrbSettings settings);
}
