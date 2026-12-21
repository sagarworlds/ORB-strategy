using OrbBot.Core.Ports;

namespace OrbBot.Infrastructure.Safety;

/// <summary>
/// The kill switch (spec section 5.3): on when the owner sends <c>/stop</c> or puts a file named <c>STOP</c> in the working
/// folder. A command turns it on and off; the file is the owner's, so only the owner removes it.
/// </summary>
public sealed class StopFileKillSwitch : IKillSwitch
{
    private readonly string _stopFilePath;
    private volatile bool _commandTriggered;

    /// <summary>Creates the switch.</summary>
    /// <param name="stopFilePath">Where the STOP file would be, such as <c>STOP</c> in the working folder.</param>
    public StopFileKillSwitch(string stopFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stopFilePath);
        _stopFilePath = stopFilePath;
    }

    /// <inheritdoc />
    public bool IsTriggered => _commandTriggered || File.Exists(_stopFilePath);

    /// <inheritdoc />
    public void Trigger(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        _commandTriggered = true;
    }

    /// <inheritdoc />
    public bool Reset()
    {
        _commandTriggered = false;
        return !File.Exists(_stopFilePath);
    }
}
