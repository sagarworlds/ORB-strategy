using OrbBot.Application.Live;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;

namespace OrbBot.Application.Execution;

/// <summary>How orders are being placed, and what differs because of it. Paper and live results are journaled apart.</summary>
/// <param name="Tag">The message prefix, such as <c>PAPER</c>.</param>
/// <param name="Title">The word that starts a summary line, such as <c>Paper</c>.</param>
/// <param name="ClosedKind">The journal kind a closed trade's rupee result is recorded under.</param>
/// <param name="StrictReconciliation">
/// True when the account holds only the bot's positions, so any position the journal does not know is a fault. A real account
/// can hold the owner's own trades, which are none of the bot's business; there only a missing position is a fault.
/// </param>
public sealed record TradingMode(string Tag, string Title, JournalKind ClosedKind, bool StrictReconciliation)
{
    /// <summary>Gets paper trading: simulated orders.</summary>
    public static TradingMode Paper { get; } = new("PAPER", "Paper", JournalKind.PaperTradeClosed, true);

    /// <summary>Gets live trading: real orders.</summary>
    public static TradingMode Live { get; } = new("LIVE", "Live", JournalKind.LiveTradeClosed, false);

    /// <summary>The trading mode of an execution mode.</summary>
    /// <param name="mode">The configured mode.</param>
    /// <returns>Paper or live; null in alerts-only mode, where nothing is ordered.</returns>
    public static TradingMode? For(ExecutionMode mode) => mode switch
    {
        ExecutionMode.Paper => Paper,
        ExecutionMode.Live => Live,
        _ => null,
    };
}
