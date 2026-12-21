namespace OrbBot.Cli;

/// <summary>Everything a command needs from the outside world, so tests can swap it.</summary>
/// <param name="Out">Where results are printed.</param>
/// <param name="Error">Where problems are printed.</param>
/// <param name="Clock">The clock.</param>
/// <param name="HttpHandler">A replacement HTTP handler; null uses the real network. Tests pass recorded responses.</param>
public sealed record CliEnvironment(TextWriter Out, TextWriter Error, TimeProvider Clock, HttpMessageHandler? HttpHandler = null);
