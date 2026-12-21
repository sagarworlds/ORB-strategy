namespace OrbBot.Cli;

/// <summary>Process exit codes, so scripts and Task Scheduler can tell outcomes apart.</summary>
internal static class ExitCodes
{
    /// <summary>The command did what was asked.</summary>
    public const int Success = 0;

    /// <summary>The command started but could not finish: data, network, login or disk problem.</summary>
    public const int Failure = 1;

    /// <summary>The command line or configuration is wrong; nothing was done.</summary>
    public const int Usage = 2;
}
