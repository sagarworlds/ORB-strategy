using System.Globalization;
using Microsoft.Extensions.Configuration;
using OrbBot.Adapters.Fyers;

namespace OrbBot.Cli;

/// <summary>Reads the <c>Fyers</c> configuration section into <see cref="FyersOptions"/>.</summary>
internal static class FyersConfiguration
{
    public static FyersOptions Read(IConfiguration configuration)
    {
        IConfigurationSection section = configuration.GetSection("Fyers");
        var options = new FyersOptions
        {
            AppId = section["AppId"] ?? string.Empty,
            AccessToken = section["AccessToken"] ?? string.Empty,
        };

        if (section["BaseUrl"] is { } baseUrl && Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri? uri))
        {
            options.BaseUrl = uri;
        }

        // The key name follows the spec's example configuration.
        if (int.TryParse(section["MaxDataCallsPerMinute"], NumberStyles.None, CultureInfo.InvariantCulture, out int perMinute))
        {
            options.MaxCallsPerMinute = perMinute;
        }

        return options;
    }
}
