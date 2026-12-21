using System.Text;
using Microsoft.Extensions.Configuration;
using OrbBot.Core.Domain;
using OrbBot.Core.Settings;
using OrbBot.Infrastructure.Configuration;

namespace OrbBot.Infrastructure.Tests;

/// <summary>Settings fail fast at startup, with the offending key in the message.</summary>
public sealed class OrbSettingsLoaderTests
{
    private static IConfiguration FromJson(string json) =>
        new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).Build();

    [Fact]
    public void The_shipped_example_config_loads_and_equals_the_owners_defaults()
    {
        IConfiguration config = new ConfigurationBuilder().AddJsonFile(RepoPaths.Of("config/appsettings.example.json")).Build();

        LoadResult<OrbSettings> result = OrbSettingsLoader.Load(config);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        OrbSettings expected = new();
        OrbSettings actual = result.Value!;
        Assert.Equal(expected.TieBreak, actual.TieBreak);
        Assert.Equal(expected.RangeStart, actual.RangeStart);
        Assert.Equal(expected.RangeEnd, actual.RangeEnd);
        Assert.Equal(expected.ConfirmFiveMinCloses, actual.ConfirmFiveMinCloses);
        Assert.Equal(expected.AllowFifteenMinClose, actual.AllowFifteenMinClose);
        Assert.Equal(expected.EntryCutoff, actual.EntryCutoff);
        Assert.Equal(expected.TimeExit, actual.TimeExit);
        Assert.Equal(expected.SkipRiskPercent, actual.SkipRiskPercent);
        Assert.Equal(expected.TargetMultiples, actual.TargetMultiples);
        Assert.Equal(expected.ExitMode, actual.ExitMode);
        Assert.Equal(expected.MaxTradesPerDay, actual.MaxTradesPerDay);
        Assert.Equal(expected.ItmDepth, actual.ItmDepth);
        Assert.Equal(expected.DefaultDelta, actual.DefaultDelta);
        Assert.Equal(expected.Underlyings, actual.Underlyings);
    }

    [Fact]
    public void An_empty_configuration_gives_the_defaults()
    {
        LoadResult<OrbSettings> result = OrbSettingsLoader.Load(FromJson("{}"));

        Assert.True(result.IsSuccess);
        Assert.Equal(new OrbSettings().EntryCutoff, result.Value!.EntryCutoff);
    }

    [Fact]
    public void Values_in_the_file_override_the_defaults()
    {
        LoadResult<OrbSettings> result = OrbSettingsLoader.Load(FromJson("""
            { "Orb": { "EntryCutoff": "13:30", "SkipRiskPercent": "0.5", "ConfirmFiveMinCloses": 3,
                       "AllowFifteenMinClose": false, "TargetMultiples": [1, 1.5, 2], "ItmDepth": 2 } }
            """));

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        OrbSettings s = result.Value!;
        Assert.Equal(new TimeOnly(13, 30), s.EntryCutoff);
        Assert.Equal(0.5m, s.SkipRiskPercent);
        Assert.Equal(3, s.ConfirmFiveMinCloses);
        Assert.False(s.AllowFifteenMinClose);
        Assert.Equal([1m, 1.5m, 2m], s.TargetMultiples);
        Assert.Equal(2, s.ItmDepth);
    }

    [Fact]
    public void An_MCX_underlying_is_read_on_the_future()
    {
        LoadResult<OrbSettings> result = OrbSettingsLoader.Load(FromJson("""
            { "Orb": { "TieBreak": "crudeoil", "Underlyings": [ { "Code": "crudeoil", "Exchange": "Mcx" } ] } }
            """));

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        Underlying crude = Assert.Single(result.Value!.Underlyings).Underlying;
        Assert.Equal(new Underlying("CRUDEOIL", Exchange.Mcx, InstrumentKind.Future), crude);
    }

    [Theory]
    [InlineData("""{ "Orb": { "EntryCutoff": "2pm" } }""", "Orb:EntryCutoff")]
    [InlineData("""{ "Orb": { "SkipRiskPercent": "abc" } }""", "Orb:SkipRiskPercent")]
    [InlineData("""{ "Orb": { "ConfirmFiveMinCloses": "two" } }""", "Orb:ConfirmFiveMinCloses")]
    [InlineData("""{ "Orb": { "AllowFifteenMinClose": "maybe" } }""", "Orb:AllowFifteenMinClose")]
    [InlineData("""{ "Orb": { "ExitMode": "Hold" } }""", "Orb:ExitMode")]
    [InlineData("""{ "Orb": { "ExitMode": "7" } }""", "Orb:ExitMode")]
    [InlineData("""{ "Orb": { "TargetMultiples": [1, "x", 3] } }""", "Orb:TargetMultiples")]
    [InlineData("""{ "Orb": { "Underlyings": [ { "Exchange": "Nse" } ] } }""", "Code is required")]
    [InlineData("""{ "Orb": { "Underlyings": [ { "Code": "NIFTY", "Exchange": "NYSE" } ] } }""", "Exchange")]
    public void A_value_that_cannot_be_read_names_the_key(string json, string fragment)
    {
        LoadResult<OrbSettings> result = OrbSettingsLoader.Load(FromJson(json));

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, e => e.Contains(fragment, StringComparison.Ordinal));
    }

    [Fact]
    public void A_readable_but_invalid_setting_is_caught_by_the_validator()
    {
        LoadResult<OrbSettings> result = OrbSettingsLoader.Load(FromJson("""{ "Orb": { "MaxTradesPerDay": 2 } }"""));

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, e => e.Contains("MaxTradesPerDay", StringComparison.Ordinal));
    }

    [Fact]
    public void Runners_mode_is_checked_against_the_configured_lots()
    {
        Assert.False(OrbSettingsLoader.Load(FromJson("""{ "Orb": { "ExitMode": "Runners" }, "Execution": { "Lots": 1 } }""")).IsSuccess);
        Assert.True(OrbSettingsLoader.Load(FromJson("""{ "Orb": { "ExitMode": "Runners" }, "Execution": { "Lots": 2 } }""")).IsSuccess);
    }

    [Fact]
    public void Unreadable_lots_are_reported()
    {
        LoadResult<OrbSettings> result = OrbSettingsLoader.Load(FromJson("""{ "Execution": { "Lots": "many" } }"""));

        Assert.Contains(result.Errors, e => e.Contains("Execution:Lots", StringComparison.Ordinal));
    }
}
