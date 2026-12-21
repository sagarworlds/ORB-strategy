using System.Globalization;

namespace OrbBot.Notifications.Telegram;

/// <summary>
/// Settings for the Telegram channel. A class rather than a record so that printing it can never expose the bot token.
/// The token and chat ID are secrets: they come from user secrets or environment variables, never from committed files.
/// </summary>
public sealed class TelegramOptions
{
    /// <summary>Gets or sets the bot token from BotFather. Never logged.</summary>
    public string BotToken { get; set; } = string.Empty;

    /// <summary>Gets or sets the owner's chat ID. Messages go only here, and commands are accepted only from here.</summary>
    public long ChatId { get; set; }

    /// <summary>Reads the chat ID from the text form used in configuration.</summary>
    /// <param name="text">The configured value.</param>
    /// <param name="chatId">The chat ID when valid.</param>
    /// <returns>True when the text is a whole number.</returns>
    public static bool TryParseChatId(string? text, out long chatId) =>
        long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out chatId);

    /// <summary>Checks the settings.</summary>
    /// <returns>Every problem found; empty when usable.</returns>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(BotToken))
        {
            errors.Add("Telegram:BotToken is missing; set it with dotnet user-secrets or the Telegram__BotToken environment variable.");
        }

        if (ChatId == 0)
        {
            errors.Add("Telegram:ChatId is missing or not a number; set it with dotnet user-secrets or the Telegram__ChatId environment variable. Commands are accepted only from this chat.");
        }

        return errors;
    }

    /// <inheritdoc />
    public override string ToString() => $"TelegramOptions(ChatId={(ChatId == 0 ? "unset" : "set")}, BotToken=redacted)";
}
