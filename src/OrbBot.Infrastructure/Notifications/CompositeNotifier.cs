using OrbBot.Core.Ports;

namespace OrbBot.Infrastructure.Notifications;

/// <summary>
/// Sends each message to every configured channel (spec section 7.3: channels are configurable). It succeeds if at least one
/// channel delivered, so a Telegram outage does not make the bot think nothing got through while the console showed it.
/// </summary>
public sealed class CompositeNotifier : INotifier
{
    private readonly IReadOnlyList<INotifier> _channels;

    /// <summary>Creates the notifier.</summary>
    /// <param name="channels">The channels; at least one.</param>
    /// <exception cref="ArgumentException">No channel was given.</exception>
    public CompositeNotifier(IReadOnlyList<INotifier> channels)
    {
        ArgumentNullException.ThrowIfNull(channels);
        if (channels.Count == 0)
        {
            throw new ArgumentException("At least one notification channel is needed.", nameof(channels));
        }

        _channels = channels;
    }

    /// <inheritdoc />
    public async Task SendAsync(Notification message, CancellationToken ct)
    {
        var failures = new List<NotificationException>();
        foreach (INotifier channel in _channels)
        {
            try
            {
                await channel.SendAsync(message, ct).ConfigureAwait(false);
            }
            catch (NotificationException ex)
            {
                failures.Add(ex);
            }
        }

        if (failures.Count == _channels.Count)
        {
            throw new NotificationException($"No channel could deliver the message: {string.Join("; ", failures.Select(f => f.Message))}", failures[0]);
        }
    }
}
