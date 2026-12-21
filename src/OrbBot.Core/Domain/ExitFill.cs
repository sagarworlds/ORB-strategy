namespace OrbBot.Core.Domain;

/// <summary>One exit of all or part of a position.</summary>
/// <param name="Reason">Why it exited.</param>
/// <param name="Level">The index level used for the exit.</param>
/// <param name="Time">When it exited (IST).</param>
/// <param name="Lots">Lots exited.</param>
/// <param name="ResultInR">The result of these lots in R.</param>
public sealed record ExitFill(ExitReason Reason, decimal Level, DateTimeOffset Time, int Lots, decimal ResultInR);
