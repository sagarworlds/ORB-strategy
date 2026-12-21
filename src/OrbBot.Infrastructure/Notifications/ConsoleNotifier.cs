using System.Globalization;
using OrbBot.Core.Ports;
using OrbBot.Core.Time;

namespace OrbBot.Infrastructure.Notifications;

/// <summary>Prints messages to the console, so a bot running without Telegram still tells the owner what it is doing.</summary>
public sealed class ConsoleNotifier : INotifier
{
    private readonly TextWriter _writer;
    private readonly TimeProvider _clock;

    /// <summary>Creates the notifier.</summary>
    /// <param name="writer">Where to print; usually <c>Console.Out</c>.</param>
    /// <param name="clock">The clock, for the time stamp.</param>
    public ConsoleNotifier(TextWriter writer, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(clock);
        _writer = writer;
        _clock = clock;
    }

    /// <inheritdoc />
    public Task SendAsync(Notification message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        try
        {
            string stamp = Ist.TimeOf(_clock.GetUtcNow()).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            string indented = message.Text.Replace("\n", "\n         ", StringComparison.Ordinal);
            lock (_writer)
            {
                _writer.WriteLine($"[{stamp}] {message.Kind,-11} {indented}");
                _writer.Flush();
            }

            return Task.CompletedTask;
        }
        catch (IOException ex)
        {
            throw new NotificationException("The console could not be written to.", ex);
        }
    }
}
