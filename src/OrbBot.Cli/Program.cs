using OrbBot.Cli;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    // First Ctrl+C stops cleanly so a half-written month is never left behind; the download resumes next time.
    e.Cancel = true;
    cancellation.Cancel();
};

return await CliApp.RunAsync(args, new CliEnvironment(Console.Out, Console.Error, TimeProvider.System), cancellation.Token);
