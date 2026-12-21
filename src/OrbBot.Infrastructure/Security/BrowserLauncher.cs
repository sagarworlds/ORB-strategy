using System.ComponentModel;
using System.Diagnostics;

namespace OrbBot.Infrastructure.Security;

/// <summary>Opens the broker's login page in the owner's browser (spec section 4.5). Only web addresses are ever opened.</summary>
public static class BrowserLauncher
{
    /// <summary>Opens an address in the default browser.</summary>
    /// <param name="url">An http or https address.</param>
    /// <returns>True when the browser was started; false when the address is not a web address or no browser could be started.</returns>
    public static bool TryOpen(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (url.Scheme is not ("http" or "https"))
        {
            return false;
        }

        try
        {
            ProcessStartInfo start = OperatingSystem.IsWindows()
                ? new ProcessStartInfo(url.ToString()) { UseShellExecute = true }
                : new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open", url.ToString()) { UseShellExecute = false };
            using Process? process = Process.Start(start);
            return process is not null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
