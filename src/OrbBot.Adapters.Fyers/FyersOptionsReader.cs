using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace OrbBot.Adapters.Fyers;

/// <summary>Reads the <c>Fyers</c> configuration section into <see cref="FyersOptions"/> (broker settings bind inside the broker's adapter).</summary>
public static class FyersOptionsReader
{
    /// <summary>Reads the options. Absent keys keep their defaults; the result still has to be validated.</summary>
    /// <param name="configuration">The application configuration.</param>
    /// <returns>The options.</returns>
    public static FyersOptions Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        IConfigurationSection section = configuration.GetSection("Fyers");
        var options = new FyersOptions
        {
            AppId = section["AppId"] ?? string.Empty,
            SecretKey = section["SecretKey"] ?? string.Empty,
            AccessToken = section["AccessToken"] ?? string.Empty,
        };

        if (Uri.TryCreate(section["BaseUrl"], UriKind.Absolute, out Uri? baseUrl))
        {
            options.BaseUrl = baseUrl;
        }

        if (Uri.TryCreate(section["RedirectUri"], UriKind.Absolute, out Uri? redirect))
        {
            options.RedirectUri = redirect;
        }

        // The key name follows the spec's example configuration.
        if (int.TryParse(section["MaxDataCallsPerMinute"], NumberStyles.None, CultureInfo.InvariantCulture, out int perMinute))
        {
            options.MaxCallsPerMinute = perMinute;
        }

        return options;
    }
}
