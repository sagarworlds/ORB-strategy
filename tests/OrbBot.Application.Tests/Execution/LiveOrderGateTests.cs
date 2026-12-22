using OrbBot.Application.Execution;

namespace OrbBot.Application.Tests.Execution;

/// <summary>Spec test 34: live mode is refused without the environment variable or without a static IP.</summary>
public sealed class LiveOrderGateTests
{
    // 8.8.8.8 stands in for any public address.
    private const string PublicIp = "8.8.8.8";

    [Fact]
    public void Test34_both_conditions_together_allow_live_orders() => Assert.Empty(LiveOrderGate.Check("true", PublicIp));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("yes")]
    [InlineData("false")]
    public void Test34_anything_but_true_in_the_environment_variable_refuses(string? value)
    {
        string problem = Assert.Single(LiveOrderGate.Check(value, PublicIp));

        Assert.Contains("ORBBOT_ENABLE_LIVE_ORDERS", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("not-an-ip")]
    [InlineData("1.2")]
    [InlineData("0.0.0.0")]
    [InlineData("127.0.0.1")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("192.168.1.10")]
    [InlineData("100.64.0.1")]
    [InlineData("169.254.1.1")]
    [InlineData("224.0.0.1")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fd00::1")]
    public void Test34_without_a_public_static_ip_live_orders_are_refused(string? ip)
    {
        string problem = Assert.Single(LiveOrderGate.Check("TRUE", ip));

        Assert.Contains("Execution:StaticIp", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("172.32.0.1")]
    [InlineData("100.128.0.1")]
    [InlineData("2001:4860:4860::8888")]
    public void Addresses_just_outside_the_private_ranges_are_public(string ip) => Assert.Empty(LiveOrderGate.Check("true", ip));
}
