using System.Text;
using OrbBot.Application.Backtesting;

namespace OrbBot.Infrastructure.Reporting;

/// <summary>Writes a rendered backtest report to <c>reports/&lt;run-id&gt;/</c>.</summary>
public static class BacktestReportWriter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Writes every file of the report, replacing an earlier run with the same id.</summary>
    /// <param name="reportsRoot">The folder that holds all runs, such as <c>reports</c>.</param>
    /// <param name="report">The rendered report.</param>
    /// <returns>The folder the files were written to.</returns>
    /// <exception cref="ReportWriteException">The folder or a file could not be written.</exception>
    public static string Write(string reportsRoot, BacktestReportFiles report)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportsRoot);
        ArgumentNullException.ThrowIfNull(report);

        string directory = Path.Combine(reportsRoot, report.RunId);
        try
        {
            Directory.CreateDirectory(directory);
            foreach ((string name, string content) in report.Files)
            {
                File.WriteAllText(Path.Combine(directory, name), content, Utf8NoBom);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ReportWriteException($"Cannot write the report to '{directory}': {ex.Message}. Check that the folder is writable.", ex);
        }

        return directory;
    }
}
