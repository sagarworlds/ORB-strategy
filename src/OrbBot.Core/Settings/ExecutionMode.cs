namespace OrbBot.Core.Settings;

/// <summary>What the bot does with a signal beyond alerting (spec section 8).</summary>
public enum ExecutionMode
{
    /// <summary>Alerts only; no order of any kind. The default.</summary>
    AlertsOnly,

    /// <summary>Simulated orders against live prices; no broker is involved and no money moves.</summary>
    Paper,

    /// <summary>Real orders. Needs the environment switch and a static IP, and arrives in Phase 5.</summary>
    Live,
}
