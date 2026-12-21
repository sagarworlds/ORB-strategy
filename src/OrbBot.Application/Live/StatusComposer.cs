using OrbBot.Core.Domain;
using OrbBot.Core.Engines;

namespace OrbBot.Application.Live;

/// <summary>Composes the reply to <c>/status</c>: today's ranges, arming state, open trade and levels.</summary>
public static class StatusComposer
{
    /// <summary>Composes the status text.</summary>
    /// <param name="data">The latest snapshot; null before the day starts.</param>
    /// <returns>The text.</returns>
    public static string Compose(SessionSnapshotData? data)
    {
        if (data is null)
        {
            return "No trading day is running yet.";
        }

        var lines = new List<string> { $"{AlertComposer.Day(data.Date)} · {data.Status}{(data.Halted ? " · kill switch ON" : string.Empty)}" };
        foreach (UnderlyingSnapshot u in data.Underlyings)
        {
            lines.Add(u.Range is { } r
                ? $"{u.Code}: H {IndianNumber.Level(r.High)} · L {IndianNumber.Level(r.Low)} · M {IndianNumber.Level(r.Mid)} · up {Arming(u.Up)} · down {Arming(u.Down)}"
                : $"{u.Code}: range not fixed yet");
        }

        if (data.Trade is { } trade)
        {
            Signal s = trade.Signal;
            lines.Add(
                $"{(trade.IsOpen ? "Open" : "Closed")} trade: {s.Underlying.Code} {(s.Direction == Direction.Upside ? "CE" : "PE")} · entry {IndianNumber.Level(s.EntryLevel)} · "
                + $"SL {IndianNumber.Level(trade.StopLevel)} · T1 {IndianNumber.Level(s.Levels.T1)} · T2 {IndianNumber.Level(s.Levels.T2)} · T3 {IndianNumber.Level(s.Levels.T3)}"
                + (trade.ResultInR is { } result ? $" · result {AlertComposer.R(result)}" : string.Empty));
        }

        return string.Join('\n', lines);
    }

    private static string Arming(DirectionState state) =>
        state.Armed ? $"{state.Count} close(s)" : "disarmed (waiting for a close inside)";
}
