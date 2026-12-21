namespace OrbBot.Core.Ports;

/// <summary>A command from the owner.</summary>
public abstract record UserCommand;

/// <summary>Show today's state.</summary>
public sealed record StatusCommand : UserCommand;

/// <summary>Trigger the kill switch: no new entries.</summary>
public sealed record StopCommand : UserCommand;

/// <summary>Allow entries again, only before the entry cutoff.</summary>
public sealed record ResumeCommand : UserCommand;

/// <summary>Finish the broker login from the phone.</summary>
/// <param name="Payload">What the owner pasted: the redirected URL, an auth code or a token. It is a secret; never log it.</param>
public sealed record LoginCommand(string Payload) : UserCommand;

/// <summary>Commands from the owner. Implementations accept only the configured chat and ignore everyone else.</summary>
public interface ICommandSource
{
    /// <summary>Reads commands until cancelled.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A stream of commands from the owner.</returns>
    IAsyncEnumerable<UserCommand> ReadAsync(CancellationToken ct);
}
