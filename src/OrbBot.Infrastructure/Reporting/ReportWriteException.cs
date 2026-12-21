namespace OrbBot.Infrastructure.Reporting;

/// <summary>A report could not be written to disk. The message names the folder and what to check.</summary>
public sealed class ReportWriteException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What failed and what to do about it.</param>
    /// <param name="innerException">The underlying cause.</param>
    public ReportWriteException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
