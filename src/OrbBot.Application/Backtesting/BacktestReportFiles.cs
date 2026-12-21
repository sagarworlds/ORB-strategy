namespace OrbBot.Application.Backtesting;

/// <summary>The rendered report: what is printed and the files written under <c>reports/&lt;run-id&gt;/</c>.</summary>
/// <param name="RunId">A name derived from the date range, underlyings and settings, so the same run gets the same folder.</param>
/// <param name="Files">File name to content. <c>report.txt</c> is exactly what is printed.</param>
public sealed record BacktestReportFiles(string RunId, IReadOnlyDictionary<string, string> Files)
{
    /// <summary>Gets the text printed to the console.</summary>
    public string ConsoleText => Files["report.txt"];
}
