namespace OrbBot.Core.Ports;

/// <summary>The owner's emergency stop: no new entries while it is triggered (spec section 5.3).</summary>
public interface IKillSwitch
{
    /// <summary>Gets whether the switch is on, by command or by a STOP file.</summary>
    bool IsTriggered { get; }

    /// <summary>Turns the switch on.</summary>
    /// <param name="reason">Who or what triggered it, for the journal.</param>
    void Trigger(string reason);

    /// <summary>Turns the command-triggered switch off.</summary>
    /// <returns>True when the switch is now off; false when a STOP file still holds it on and the owner must delete it.</returns>
    bool Reset();
}
