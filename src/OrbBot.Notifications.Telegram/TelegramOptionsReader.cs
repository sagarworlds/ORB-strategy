using Microsoft.Extensions.Configuration;

namespace OrbBot.Notifications.Telegram;

/// <summary>Reads the <c>Telegram</c> configuration section into <see cref="TelegramOptions"/> (these settings bind inside their own adapter).</summary>
public static class TelegramOptionsReader
{
    /// <summary>Reads the options. Absent or unreadable keys leave the defaults, which <see cref="TelegramOptions.Validate"/> then reports.</summary>
    /// <param name="configuration">The application configuration.</param>
    /// <returns>The options.</returns>
    public static TelegramOptions Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        IConfigurationSection section = configuration.GetSection("Telegram");
        return new TelegramOptions
        {
            BotToken = section["BotToken"] ?? string.Empty,
            ChatId = TelegramOptions.TryParseChatId(section["ChatId"], out long chatId) ? chatId : 0,
        };
    }
}
