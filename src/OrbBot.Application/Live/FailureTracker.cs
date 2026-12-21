using OrbBot.Core.Ports;

namespace OrbBot.Application.Live;

/// <summary>
/// Counts failures in a row and alerts once when they reach the threshold (spec section 5.3: after 3 failures, alert once
/// and keep trying). A success starts the count again.
/// </summary>
public sealed class FailureTracker
{
    private readonly int _threshold;
    private readonly AlertService _alerts;
    private int _consecutive;
    private bool _alerted;

    /// <summary>Creates the tracker.</summary>
    /// <param name="options">Supplies the threshold.</param>
    /// <param name="alerts">Where the alert goes.</param>
    public FailureTracker(LiveOptions options, AlertService alerts)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(alerts);
        _threshold = options.ApiFailureAlertThreshold;
        _alerts = alerts;
    }

    /// <summary>Records a success.</summary>
    public void RecordSuccess()
    {
        _consecutive = 0;
        _alerted = false;
    }

    /// <summary>Records a failure and alerts if this is the one that reaches the threshold.</summary>
    /// <param name="day">The trading date.</param>
    /// <param name="what">What was being done, such as <c>candle data</c>.</param>
    /// <param name="reason">Why it failed.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that completes when any alert was attempted.</returns>
    public async Task RecordFailureAsync(DateOnly day, string what, string reason, CancellationToken ct)
    {
        _consecutive++;
        if (_consecutive >= _threshold && !_alerted)
        {
            _alerted = true;
            await _alerts.SendAsync(day, new Notification(NotificationKind.Warning, $"{what}: {_consecutive} failures in a row, still trying · {reason}"), ct).ConfigureAwait(false);
        }
    }
}
