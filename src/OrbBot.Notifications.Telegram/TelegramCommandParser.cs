using OrbBot.Core.Ports;

namespace OrbBot.Notifications.Telegram;

/// <summary>What a message from the owner means.</summary>
/// <param name="Command">The command, or null when the message is not one the bot acts on.</param>
/// <param name="Reply">What to say back instead of acting, such as usage help; null for none.</param>
public sealed record ParsedMessage(UserCommand? Command, string? Reply);

/// <summary>Turns message text into commands (spec section 7.2).</summary>
public static class TelegramCommandParser
{
    /// <summary>The help text for commands the bot does not know.</summary>
    public const string Help = "Commands: /status, /stop, /resume, /login <redirected url>";

    /// <summary>Parses a message.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The meaning. Plain chatter that is not a command is ignored without a reply.</returns>
    public static ParsedMessage Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !text.TrimStart().StartsWith('/'))
        {
            return new ParsedMessage(null, null);
        }

        string trimmed = text.Trim();
        int space = trimmed.IndexOfAny([' ', '\t', '\n']);
        string head = space < 0 ? trimmed : trimmed[..space];
        string rest = space < 0 ? string.Empty : trimmed[(space + 1)..].Trim();

        // Groups send commands as /status@BotName.
        int at = head.IndexOf('@', StringComparison.Ordinal);
        string name = (at < 0 ? head : head[..at]).ToLowerInvariant();

        return name switch
        {
            "/status" => new ParsedMessage(new StatusCommand(), null),
            "/stop" => new ParsedMessage(new StopCommand(), null),
            "/resume" => new ParsedMessage(new ResumeCommand(), null),
            "/login" when rest.Length > 0 => new ParsedMessage(new LoginCommand(rest), null),
            "/login" => new ParsedMessage(null, "Send /login followed by the URL the broker redirected you to."),
            _ => new ParsedMessage(null, Help),
        };
    }
}
