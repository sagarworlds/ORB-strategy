namespace OrbBot.Application.Live;

/// <summary>Timing and delivery settings for live mode (spec sections 5.2, 5.3 and 9).</summary>
public sealed record LiveOptions
{
    /// <summary>Gets how long after a candle closes to ask for it, so the provider has published it.</summary>
    public TimeSpan CandleCloseBuffer { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Gets how long to keep asking for a missing candle before skipping that check.</summary>
    public TimeSpan CandleRetryWindow { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Gets the wait between asks for a missing candle.</summary>
    public TimeSpan CandleRetryInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Gets how often to read the index price while a trade is open.</summary>
    public TimeSpan PricePollInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Gets how long without a price before alerting that the feed is stale.</summary>
    public TimeSpan StaleFeedAfter { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Gets how many failures in a row trigger one alert; the bot keeps trying afterwards.</summary>
    public int ApiFailureAlertThreshold { get; init; } = 3;

    /// <summary>Gets how often to re-check a broker session that needs a login.</summary>
    public TimeSpan LoginPollInterval { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Gets when the daily summary is sent (IST).</summary>
    public TimeOnly SummaryTime { get; init; } = new(15, 20);

    /// <summary>Gets the lots per trade shown in plans.</summary>
    public int Lots { get; init; } = 1;

    /// <summary>Gets how many times a message is tried before it is given up and journaled.</summary>
    public int NotificationAttempts { get; init; } = 3;

    /// <summary>Gets the wait between attempts to send a message.</summary>
    public TimeSpan NotificationRetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Gets the execution mode, which decides whether orders are simulated and rupee results are reported.</summary>
    public OrbBot.Core.Settings.ExecutionMode Mode { get; init; } = OrbBot.Core.Settings.ExecutionMode.AlertsOnly;

    /// <summary>
    /// Gets whether the kill switch also exits an open position (spec section 5.3). It only applies when orders are placed,
    /// so in alerts-only mode it is ignored: there is nothing to exit, and the owner's own position is theirs to manage.
    /// </summary>
    public bool ExitOnKillSwitch { get; init; }

    /// <summary>Gets the data provider's name for the startup message; comes from the configured adapter, never from code.</summary>
    public string DataProviderName { get; init; } = "data";

    /// <summary>Gets the orders label for the startup message, such as <c>off</c>.</summary>
    public string OrdersLabel { get; init; } = "off";

    /// <summary>Checks the options.</summary>
    /// <returns>Every problem found; empty when the options are usable.</returns>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        void Positive(TimeSpan value, string name)
        {
            if (value <= TimeSpan.Zero)
            {
                errors.Add($"{name} must be positive.");
            }
        }

        Positive(CandleCloseBuffer + TimeSpan.FromTicks(1), nameof(CandleCloseBuffer));
        Positive(CandleRetryWindow, nameof(CandleRetryWindow));
        Positive(CandleRetryInterval, nameof(CandleRetryInterval));
        Positive(PricePollInterval, nameof(PricePollInterval));
        Positive(StaleFeedAfter, nameof(StaleFeedAfter));
        Positive(LoginPollInterval, nameof(LoginPollInterval));
        Positive(NotificationRetryDelay, nameof(NotificationRetryDelay));

        if (CandleCloseBuffer < TimeSpan.Zero)
        {
            errors.Add("CandleCloseBuffer must not be negative.");
        }

        if (ApiFailureAlertThreshold < 1 || NotificationAttempts < 1 || Lots < 1)
        {
            errors.Add("ApiFailureAlertThreshold, NotificationAttempts and Lots must be at least 1.");
        }

        return errors;
    }
}
