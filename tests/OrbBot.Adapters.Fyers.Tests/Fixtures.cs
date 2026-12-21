namespace OrbBot.Adapters.Fyers.Tests;

/// <summary>
/// Sample responses shaped like the Fyers history API as documented. They are hand-built, not captured from the live
/// service, so replace them with real recordings once one can be taken (see docs/adapters/fyers.md).
/// Epochs are UTC: 1797911100 is 2026-12-22 03:45 UTC, which is 09:15 IST.
/// </summary>
internal static class Fixtures
{
    public const string FiveMinuteOk = """
        {"s":"ok","code":200,"message":"","candles":[
          [1797911100,25800.5,25803.85,25798.35,25801.6,0],
          [1797911400,25801.6,25812.0,25800.1,25810.25,0],
          [1797911700,25810.25,25815.4,25809.0,25814.0,0]]}
        """;

    public const string NoData = """{"s":"no_data","code":200,"message":"","nextTime":0}""";

    public const string InvalidSymbol = """{"s":"error","code":-300,"message":"Please provide a valid symbol"}""";

    public const string BadToken = """{"s":"error","code":-16,"message":"Could not authenticate the user"}""";

    public const string ExpiredToken = """{"s":"error","code":-15,"message":"Please provide a valid token"}""";

    public const string RateLimited = """{"s":"error","code":429,"message":"Request limit reached"}""";

    public const string ProfileOk = """{"s":"ok","code":200,"message":"","data":{"name":"X"}}""";
}
