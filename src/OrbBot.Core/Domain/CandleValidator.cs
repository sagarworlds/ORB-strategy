using OrbBot.Core.Time;

namespace OrbBot.Core.Domain;

/// <summary>
/// Checks a candle for internal consistency (spec section 5.2). Bad data is rejected, never repaired:
/// the bot must not guess.
/// </summary>
public static class CandleValidator
{
    /// <summary>Validates a candle.</summary>
    /// <param name="candle">The candle to check.</param>
    /// <returns>Null when the candle is valid, otherwise a short description of the problem.</returns>
    public static string? FindProblem(Candle candle)
    {
        ArgumentNullException.ThrowIfNull(candle);

        if (candle.Open <= 0 || candle.High <= 0 || candle.Low <= 0 || candle.Close <= 0)
        {
            return "prices must be positive";
        }

        if (candle.Low > candle.High)
        {
            return "low is above high";
        }

        if (candle.Open < candle.Low || candle.Open > candle.High)
        {
            return "open is outside the low-high range";
        }

        if (candle.Close < candle.Low || candle.Close > candle.High)
        {
            return "close is outside the low-high range";
        }

        TimeOnly start = Ist.TimeOf(candle.Start);
        int length = (int)candle.Interval;

        // Boundaries are measured from the top of the hour, which is how NSE and BSE align 5- and 15-minute bars.
        bool onBoundary = start.Second == 0 && start.Millisecond == 0 && start.Minute % length == 0;
        if (!onBoundary)
        {
            return $"start {start:HH:mm:ss} is not on a {length}-minute boundary";
        }

        return null;
    }
}
