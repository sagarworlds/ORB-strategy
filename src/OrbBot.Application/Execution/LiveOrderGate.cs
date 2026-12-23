using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;

namespace OrbBot.Application.Execution;

/// <summary>
/// The conditions for real orders that can be checked before the day starts (spec section 8). All must hold besides
/// <c>Execution:Mode=Live</c>; a ready broker session is checked separately, when the day starts.
/// </summary>
public static class LiveOrderGate
{
    /// <summary>The environment variable that must be <c>true</c>. It is read from the process environment only, so a settings file cannot turn real orders on by itself.</summary>
    public const string EnableVariable = "ORBBOT_ENABLE_LIVE_ORDERS";

    /// <summary>Checks the conditions.</summary>
    /// <param name="enableVariable">The value of <see cref="EnableVariable"/> in the process environment, or null when unset.</param>
    /// <param name="staticIp">The configured static IP, or null when none.</param>
    /// <returns>Everything that stops live orders; empty when nothing does.</returns>
    public static IReadOnlyList<string> Check(string? enableVariable, string? staticIp)
    {
        var problems = new List<string>();
        if (!string.Equals(enableVariable?.Trim(), "true", StringComparison.OrdinalIgnoreCase))
        {
            problems.Add($"Execution:Mode is Live but the environment variable {EnableVariable} is not 'true'; real orders stay off until you set it on this machine.");
        }

        if (string.IsNullOrWhiteSpace(staticIp))
        {
            problems.Add("Execution:Mode is Live but Execution:StaticIp is empty; exchanges accept API orders only from a static IP registered with your broker.");
        }
        else if (!IsFullAddress(staticIp.Trim(), out IPAddress? address) || !IsPublic(address))
        {
            problems.Add($"Execution:StaticIp '{staticIp}' is not a public IP address; give the static IP your internet provider assigned and your broker has on record.");
        }

        return problems;
    }

    // A short form such as "1.2" also parses as an IPv4 address, so what was written must be what it means.
    private static bool IsFullAddress(string text, [NotNullWhen(true)] out IPAddress? address) =>
        IPAddress.TryParse(text, out address) && (address.AddressFamily != AddressFamily.InterNetwork || address.ToString() == text);

    private static bool IsPublic(IPAddress address)
    {
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return !address.IsIPv6LinkLocal && !address.IsIPv6UniqueLocal && !address.IsIPv6Multicast && !address.IsIPv4MappedToIPv6;
        }

        byte[] octets = address.GetAddressBytes();

        // Private, carrier-grade NAT, link-local and multicast ranges never reach a broker as themselves.
        return octets[0] is not (0 or 10 or 127)
            && !(octets[0] == 100 && octets[1] is >= 64 and <= 127)
            && !(octets[0] == 169 && octets[1] == 254)
            && !(octets[0] == 172 && octets[1] is >= 16 and <= 31)
            && !(octets[0] == 192 && octets[1] == 168)
            && octets[0] < 224;
    }
}
