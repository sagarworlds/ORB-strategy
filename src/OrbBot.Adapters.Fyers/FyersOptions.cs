using OrbBot.Core.Throttling;

namespace OrbBot.Adapters.Fyers;

/// <summary>
/// Settings for the Fyers adapter. A class rather than a record so that printing it can never expose the access token.
/// Secrets come from user secrets or environment variables, never from committed files.
/// </summary>
public sealed class FyersOptions
{
    /// <summary>Gets or sets the app id issued by Fyers.</summary>
    public string AppId { get; set; } = string.Empty;

    /// <summary>Gets or sets the app secret used to prove the app's identity when exchanging a login code. Never logged.</summary>
    public string SecretKey { get; set; } = string.Empty;

    /// <summary>Gets or sets today's access token when it is given directly (command-line tools). The bot itself keeps it encrypted in the token store. Never logged.</summary>
    public string AccessToken { get; set; } = string.Empty;

    /// <summary>Gets or sets where the broker's login page sends the browser back to. The worker listens here on 127.0.0.1.</summary>
    public Uri RedirectUri { get; set; } = new("http://127.0.0.1:5005/callback");

    /// <summary>Gets or sets the market data API base address.</summary>
    public Uri BaseUrl { get; set; } = new("https://api-t1.fyers.in");

    /// <summary>Gets or sets the most calls per second. Kept below the plan's limit as headroom.</summary>
    public int MaxCallsPerSecond { get; set; } = 4;

    /// <summary>Gets or sets the most calls per minute. Kept below the plan's limit: going over repeatedly blocks API access for the day.</summary>
    public int MaxCallsPerMinute { get; set; } = 40;

    /// <summary>Gets or sets the most calls per day, with headroom below the plan's limit.</summary>
    public int MaxCallsPerDay { get; set; } = 4_500;

    /// <summary>Gets or sets the most days one intraday history request may cover.</summary>
    public int MaxDaysPerRequest { get; set; } = 100;

    /// <summary>Gets or sets how many times a request is tried before giving up.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Gets or sets the wait before the first retry; it doubles each time.</summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Gets the rate limits as throttle input.</summary>
    /// <returns>The per-second, per-minute and per-day limits.</returns>
    public IReadOnlyList<RateLimit> RateLimits() =>
    [
        new RateLimit(MaxCallsPerSecond, TimeSpan.FromSeconds(1)),
        new RateLimit(MaxCallsPerMinute, TimeSpan.FromMinutes(1)),
        new RateLimit(MaxCallsPerDay, TimeSpan.FromDays(1)),
    ];

    /// <summary>Checks the settings.</summary>
    /// <returns>Every problem found; empty when the settings are usable.</returns>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(AppId))
        {
            errors.Add("Fyers:AppId is missing; set it with dotnet user-secrets or the Fyers__AppId environment variable.");
        }

        if (string.IsNullOrWhiteSpace(AccessToken))
        {
            errors.Add("Fyers:AccessToken is missing; log in to Fyers and set today's token with dotnet user-secrets or the Fyers__AccessToken environment variable.");
        }

        if (MaxCallsPerSecond < 1 || MaxCallsPerMinute < 1 || MaxCallsPerDay < 1)
        {
            errors.Add("Fyers call limits must each allow at least one call.");
        }

        if (MaxDaysPerRequest < 1 || MaxAttempts < 1)
        {
            errors.Add("Fyers:MaxDaysPerRequest and Fyers:MaxAttempts must be at least 1.");
        }

        return errors;
    }

    /// <summary>Checks the settings the live bot needs: it logs in itself, so it needs the secret and the redirect, not a pasted token.</summary>
    /// <returns>Every problem found; empty when usable.</returns>
    public IReadOnlyList<string> ValidateForLive()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(AppId))
        {
            errors.Add("Fyers:AppId is missing; set it with dotnet user-secrets or the Fyers__AppId environment variable.");
        }

        if (string.IsNullOrWhiteSpace(SecretKey))
        {
            errors.Add("Fyers:SecretKey is missing; set it with dotnet user-secrets or the Fyers__SecretKey environment variable.");
        }

        if (!RedirectUri.IsLoopback)
        {
            errors.Add("Fyers:RedirectUri must be a loopback address such as http://127.0.0.1:5005/callback so the worker can catch the login on this PC.");
        }

        if (MaxCallsPerSecond < 1 || MaxCallsPerMinute < 1 || MaxCallsPerDay < 1 || MaxAttempts < 1)
        {
            errors.Add("Fyers call limits and MaxAttempts must each be at least 1.");
        }

        return errors;
    }

    /// <inheritdoc />
    public override string ToString() => $"FyersOptions(BaseUrl={BaseUrl}, AppId={(string.IsNullOrEmpty(AppId) ? "unset" : "set")}, AccessToken=redacted)";
}
