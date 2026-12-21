using OrbBot.Core.Domain;
using OrbBot.Core.Settings;

namespace OrbBot.Core.Tests;

/// <summary>Settings are validated at startup so a bad value fails fast with an actionable message.</summary>
public sealed class OrbSettingsValidatorTests
{
    private static SettingsValidation Check(OrbSettings settings, int lots = 1) => OrbSettingsValidator.Validate(settings, lots);

    [Fact]
    public void The_defaults_are_the_owners_rules_and_are_valid()
    {
        var settings = new OrbSettings();

        Assert.True(Check(settings).IsValid);
        Assert.Equal(new TimeOnly(9, 15), settings.RangeStart);
        Assert.Equal(new TimeOnly(9, 30), settings.RangeEnd);
        Assert.Equal(2, settings.ConfirmFiveMinCloses);
        Assert.True(settings.AllowFifteenMinClose);
        Assert.Equal(new TimeOnly(14, 0), settings.EntryCutoff);
        Assert.Equal(new TimeOnly(15, 15), settings.TimeExit);
        Assert.Equal(0.4m, settings.SkipRiskPercent);
        Assert.Equal([1m, 2m, 3m], settings.TargetMultiples);
        Assert.Equal(ExitMode.BookAtT1, settings.ExitMode);
        Assert.Equal(1, settings.MaxTradesPerDay);
        Assert.Equal(1, settings.ItmDepth);
        Assert.Equal(0.65m, settings.DefaultDelta);
        Assert.Equal("NIFTY", settings.TieBreak);
    }

    public static TheoryData<OrbSettings, string> Invalid() => new()
    {
        { new OrbSettings { Underlyings = [] }, "at least one underlying" },
        { new OrbSettings { Underlyings = [new UnderlyingSetting(Underlying.Nifty, false)] }, "at least one underlying" },
        { new OrbSettings { Underlyings = [new UnderlyingSetting(Underlying.Nifty), new UnderlyingSetting(Underlying.Nifty)] }, "more than once" },
        { new OrbSettings { TieBreak = "BANKNIFTY" }, "TieBreak" },
        { new OrbSettings { RangeEnd = new TimeOnly(9, 45) }, "15 minutes apart" },
        { new OrbSettings { EntryCutoff = new TimeOnly(9, 30) }, "EntryCutoff" },
        { new OrbSettings { TimeExit = new TimeOnly(13, 0) }, "TimeExit" },
        { new OrbSettings { ConfirmFiveMinCloses = 0 }, "ConfirmFiveMinCloses" },
        { new OrbSettings { SkipRiskPercent = 0m }, "SkipRiskPercent" },
        { new OrbSettings { SkipRiskPercent = 100m }, "SkipRiskPercent" },
        { new OrbSettings { TargetMultiples = [1m, 2m] }, "exactly three" },
        { new OrbSettings { TargetMultiples = [1m, 1m, 3m] }, "strictly increasing" },
        { new OrbSettings { TargetMultiples = [0m, 2m, 3m] }, "strictly increasing" },
        { new OrbSettings { MaxTradesPerDay = 2 }, "MaxTradesPerDay" },
        { new OrbSettings { ItmDepth = 0 }, "ItmDepth" },
        { new OrbSettings { DefaultDelta = 0m }, "DefaultDelta" },
        { new OrbSettings { DefaultDelta = 1.5m }, "DefaultDelta" },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void A_bad_value_is_reported_with_the_setting_name(OrbSettings settings, string expectedFragment)
    {
        SettingsValidation result = Check(settings);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains(expectedFragment, StringComparison.Ordinal));
    }

    [Fact]
    public void Runners_mode_needs_at_least_two_lots()
    {
        var runners = new OrbSettings { ExitMode = ExitMode.Runners };

        Assert.False(Check(runners, lots: 1).IsValid);
        Assert.True(Check(runners, lots: 2).IsValid);
    }

    [Fact]
    public void Every_problem_is_reported_in_one_pass()
    {
        SettingsValidation result = Check(new OrbSettings { ItmDepth = 0, DefaultDelta = 0m, ConfirmFiveMinCloses = 0 });

        Assert.Equal(3, result.Errors.Count);
    }
}
