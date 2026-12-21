namespace OrbBot.Core.Ports;

/// <summary>Keeps the PC from sleeping while the bot runs.</summary>
public interface IKeepAwake
{
    /// <summary>Starts preventing sleep.</summary>
    /// <returns>A scope; dispose it to allow sleep again.</returns>
    IDisposable Begin();
}
