using OrbBot.Adapters.Fyers;
using OrbBot.Adapters.Paper;
using OrbBot.Application.Execution;
using OrbBot.Application.Live;
using OrbBot.Core.Settings;
using OrbBot.Notifications.Telegram;

namespace OrbBot.Composition;

/// <summary>Which adapter plays each role (spec section 4.1). Config picks one per role; different roles may use different brokers.</summary>
/// <param name="MarketData">Candles and quotes.</param>
/// <param name="Catalog">Expiries and strikes; <c>None</c> means alerts carry index levels only.</param>
/// <param name="Session">The daily broker login.</param>
/// <param name="Execution">Order execution: <c>None</c> (alerts only) or <c>Paper</c> (simulated orders).</param>
public sealed record ProviderSelection(string MarketData, string Catalog, string Session, string Execution);

/// <summary>Everything the bot reads from configuration, validated.</summary>
/// <param name="Settings">The strategy settings.</param>
/// <param name="Live">Live timing and delivery settings.</param>
/// <param name="Fyers">Fyers settings.</param>
/// <param name="Telegram">Telegram settings.</param>
/// <param name="Orders">Order settings: sizing limits, entry limit, lot sizes.</param>
/// <param name="Paper">Simulated executor settings.</param>
/// <param name="Providers">Which adapter plays each role.</param>
/// <param name="Channels">The notification channels, such as <c>Telegram</c> and <c>Console</c>.</param>
/// <param name="JournalPath">The journal database file.</param>
/// <param name="CalendarPath">The holiday calendar file.</param>
/// <param name="StopFilePath">The kill-switch STOP file.</param>
/// <param name="KeyDirectory">Where the Data Protection key ring is kept.</param>
/// <param name="TokenDirectory">Where encrypted tokens are kept.</param>
/// <param name="OpenBrowser">Whether the worker opens the broker login page itself.</param>
public sealed record OrbConfiguration(
    OrbSettings Settings,
    LiveOptions Live,
    FyersOptions Fyers,
    TelegramOptions Telegram,
    ExecutionOptions Orders,
    PaperOptions Paper,
    ProviderSelection Providers,
    IReadOnlyList<string> Channels,
    string JournalPath,
    string CalendarPath,
    string StopFilePath,
    string KeyDirectory,
    string TokenDirectory,
    bool OpenBrowser);
