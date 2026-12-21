namespace OrbBot.Core.Settings;

/// <summary>Validates <see cref="OrbSettings"/> so a bad value fails at startup instead of mid-session.</summary>
public static class OrbSettingsValidator
{
    /// <summary>Checks the settings.</summary>
    /// <param name="settings">The settings to check.</param>
    /// <param name="lots">Lots per trade from the execution settings; Runners mode needs at least 2.</param>
    /// <returns>Every problem found, so the owner can fix them in one pass.</returns>
    public static SettingsValidation Validate(OrbSettings settings, int lots)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var errors = new List<string>();

        if (settings.Underlyings.Count == 0 || settings.Underlyings.All(u => !u.Enabled))
        {
            errors.Add("Orb:Underlyings must enable at least one underlying.");
        }

        if (settings.Underlyings.GroupBy(u => u.Underlying.Code, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
        {
            errors.Add("Orb:Underlyings lists the same code more than once.");
        }

        if (!settings.Underlyings.Any(u => u.Enabled && string.Equals(u.Underlying.Code, settings.TieBreak, StringComparison.OrdinalIgnoreCase)))
        {
            errors.Add($"Orb:TieBreak '{settings.TieBreak}' must be one of the enabled underlyings.");
        }

        if (settings.RangeEnd - settings.RangeStart != TimeSpan.FromMinutes(15))
        {
            errors.Add("Orb:RangeStart and Orb:RangeEnd must be exactly 15 minutes apart; the range is one 15-minute candle.");
        }

        if (settings.EntryCutoff <= settings.RangeEnd)
        {
            errors.Add("Orb:EntryCutoff must be after Orb:RangeEnd.");
        }

        if (settings.TimeExit < settings.EntryCutoff)
        {
            errors.Add("Orb:TimeExit must not be before Orb:EntryCutoff.");
        }

        if (settings.ConfirmFiveMinCloses < 1)
        {
            errors.Add("Orb:ConfirmFiveMinCloses must be at least 1.");
        }

        if (settings.SkipRiskPercent <= 0 || settings.SkipRiskPercent >= 100)
        {
            errors.Add("Orb:SkipRiskPercent must be above 0 and below 100.");
        }

        ValidateTargets(settings, errors);

        if (settings.MaxTradesPerDay != 1)
        {
            // Spec 3.7 fixes one trade a day and says any exit ends the day. How a second concurrent trade
            // would interact with that is a trading decision for the owner, so other values are refused.
            errors.Add("Orb:MaxTradesPerDay must be 1 until the owner defines how more than one trade a day behaves.");
        }

        if (settings.ItmDepth < 1)
        {
            errors.Add("Orb:ItmDepth must be at least 1.");
        }

        if (settings.DefaultDelta is <= 0 or > 1)
        {
            errors.Add("Orb:DefaultDelta must be above 0 and at most 1.");
        }

        if (settings.ExitMode == ExitMode.Runners && lots < 2)
        {
            errors.Add("Orb:ExitMode 'Runners' needs Execution:Lots of at least 2.");
        }

        return new SettingsValidation(errors);
    }

    private static void ValidateTargets(OrbSettings settings, List<string> errors)
    {
        IReadOnlyList<decimal> multiples = settings.TargetMultiples;
        if (multiples.Count != 3)
        {
            errors.Add("Orb:TargetMultiples must list exactly three values for T1, T2 and T3.");
            return;
        }

        if (multiples[0] <= 0 || multiples[1] <= multiples[0] || multiples[2] <= multiples[1])
        {
            errors.Add("Orb:TargetMultiples must be positive and strictly increasing.");
        }
    }
}
