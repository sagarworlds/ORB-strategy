using Microsoft.Extensions.Logging;
using OrbBot.Adapters.Fyers;
using OrbBot.Adapters.Paper;
using OrbBot.Application.Execution;
using OrbBot.Application.Live;
using OrbBot.Core.Domain;
using OrbBot.Core.Engines;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;
using OrbBot.Core.Throttling;
using OrbBot.Infrastructure;
using OrbBot.Infrastructure.Calendar;
using OrbBot.Infrastructure.Journal;
using OrbBot.Infrastructure.Notifications;
using OrbBot.Infrastructure.Safety;
using OrbBot.Infrastructure.Security;
using OrbBot.Notifications.Telegram;

namespace OrbBot.Composition;

/// <summary>Replacements for the outside world, so tests can wire the real bot to fakes.</summary>
/// <param name="HttpHandler">Replaces the network for Fyers calls.</param>
/// <param name="Telegram">Replaces the Telegram service.</param>
public sealed record CompositionOverrides(HttpMessageHandler? HttpHandler = null, ITelegramApi? Telegram = null);

/// <summary>
/// The one place where adapters are chosen by name and everything is wired together by hand (pure dependency injection).
/// Adding a broker means adding a case here; nothing in Core or Application changes (spec section 4.6).
/// </summary>
public static class LiveCompositionRoot
{
    /// <summary>Wires the bot.</summary>
    /// <param name="config">Validated configuration.</param>
    /// <param name="logs">Logger factory.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="console">Where the console channel prints.</param>
    /// <param name="overrides">Replacements for the network, for tests; null for the real thing.</param>
    /// <returns>The wired bot, or what is wrong (for example a missing holiday calendar).</returns>
    public static LoadResult<LiveApp> Create(OrbConfiguration config, ILoggerFactory logs, TimeProvider clock, TextWriter console, CompositionOverrides? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(logs);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(console);

        LoadResult<HolidayCalendar> calendar = HolidayCalendar.LoadFile(config.CalendarPath);
        if (!calendar.IsSuccess)
        {
            return LoadResult.Failure<LiveApp>(calendar.Errors);
        }

        FyersOptions fyers = config.Fyers;
        var http = overrides?.HttpHandler is { } handler ? new HttpClient(handler, disposeHandler: false) : new HttpClient();
        var tokens = new DataProtectionTokenStore(config.KeyDirectory, config.TokenDirectory, logs.CreateLogger<DataProtectionTokenStore>());
        var credentials = new StoredFyersCredentials(fyers, tokens, clock);
        var throttle = new CallThrottle(fyers.RateLimits(), clock);

        // MarketData, Catalog and Session each name an adapter; only Fyers exists so far (the reader has already checked the names).
        ICandleSource candles = new FyersHistoryClient(http, fyers, credentials, throttle, clock, logs.CreateLogger<FyersHistoryClient>());
        FyersOptionChainCatalog? catalog = string.Equals(config.Providers.Catalog, "None", StringComparison.OrdinalIgnoreCase)
            ? null
            : new FyersOptionChainCatalog(http, fyers, credentials, throttle, clock, logs.CreateLogger<FyersOptionChainCatalog>());
        IQuoteSource quotes = new FyersQuoteClient(http, fyers, credentials, throttle, catalog, clock, logs.CreateLogger<FyersQuoteClient>());
        var brokerSession = new FyersBrokerSession(http, fyers, tokens, clock, logs.CreateLogger<FyersBrokerSession>());
        IReadOnlyList<IBrokerSession> sessions = [brokerSession];

        var journal = new SqliteTradeJournal(config.JournalPath);
        var writer = new JournalWriter(journal, clock);
        INotifier notifier = BuildNotifier(config, clock, console, overrides, logs, out ICommandSource? commandSource);

        var alerts = new AlertService(notifier, writer, clock, config.Live, logs.CreateLogger<AlertService>());
        var failures = new FailureTracker(config.Live, alerts);
        var fetcher = new CandleFetcher(candles, clock, config.Live, failures, logs.CreateLogger<CandleFetcher>());
        var gate = new SessionGate(sessions, alerts, clock, config.Live, logs.CreateLogger<SessionGate>());
        var planner = new OptionPlanner(catalog, quotes, config.Settings, logs.CreateLogger<OptionPlanner>());
        var kill = new StopFileKillSwitch(config.StopFilePath);
        IExecutionGateway gateway = BuildGateway(config, catalog, quotes, writer, alerts, clock, logs);
        var monitor = new TradeMonitor(quotes, new ExitEngine(config.Settings), writer, alerts, failures, gateway, kill, clock, config.Live, logs.CreateLogger<TradeMonitor>());
        var day = new DayEngine(config.Settings, new OrbSignalEngine(config.Settings, new RiskFilter()));
        var snapshot = new SessionSnapshot();

        var reader = new PerformanceReader(journal);
        IReadOnlyList<Exchange> exchanges = config.Settings.Underlyings.Where(u => u.Enabled).Select(u => u.Underlying.Exchange).Distinct().ToArray();
        var weekly = new WeeklySummaryService(reader, calendar.Value!, exchanges, writer, alerts, TradingMode.For(config.Live.Mode));

        var session = new LiveSession(config.Settings, config.Live, day, calendar.Value!, fetcher, gate, planner, monitor, alerts, writer, kill, gateway, reader, weekly, snapshot, clock, logs.CreateLogger<LiveSession>());
        var commands = new CommandProcessor(snapshot, kill, sessions, gate, notifier, writer, clock, config.Settings, logs.CreateLogger<CommandProcessor>());
        var listener = new LoginCallbackListener(fyers.RedirectUri, logs.CreateLogger<LoginCallbackListener>());

        return LoadResult.Success(new LiveApp(config, session, gateway, commands, commandSource, sessions, gate, listener, WindowsKeepAwake.ForCurrentPlatform(), notifier, snapshot, tokens, journal, http));
    }

    /// <summary>
    /// Picks order handling by mode. No broker adapter places real orders yet, so Live never gets here: it is refused when the
    /// configuration is read.
    /// </summary>
    private static IExecutionGateway BuildGateway(OrbConfiguration config, IInstrumentCatalog? catalog, IQuoteSource quotes, JournalWriter writer, AlertService alerts, TimeProvider clock, ILoggerFactory logs)
    {
        if (config.Live.Mode != ExecutionMode.Paper)
        {
            return new NoExecutionGateway(config.Live.Lots);
        }

        var executor = new PaperOrderExecutor(quotes, config.Paper, clock, logs.CreateLogger<PaperOrderExecutor>());
        var sender = new OrderSender(executor, new CallThrottle([new RateLimit(config.Orders.MaxOrdersPerSecond, TimeSpan.FromSeconds(1))], clock), writer);
        var account = new BrokerAccount(executor, logs.CreateLogger<BrokerAccount>());
        var contracts = new ContractResolver(catalog, config.Orders, logs.CreateLogger<ContractResolver>());
        return new OrderExecutionGateway(sender, account, executor, contracts, config.Orders, config.Live, writer, alerts, new NoStopProtection(), TradingMode.Paper, config.Settings.ExitMode, clock, logs.CreateLogger<OrderExecutionGateway>());
    }

    private static CompositeNotifier BuildNotifier(OrbConfiguration config, TimeProvider clock, TextWriter console, CompositionOverrides? overrides, ILoggerFactory logs, out ICommandSource? commandSource)
    {
        var channels = new List<INotifier>();
        commandSource = null;

        foreach (string channel in config.Channels)
        {
            if (string.Equals(channel, "Console", StringComparison.OrdinalIgnoreCase))
            {
                channels.Add(new ConsoleNotifier(console, clock));
            }
            else if (string.Equals(channel, "Telegram", StringComparison.OrdinalIgnoreCase))
            {
                ITelegramApi api = overrides?.Telegram ?? new TelegramBotApi(config.Telegram);
                channels.Add(new TelegramNotifier(api, config.Telegram));
                commandSource = new TelegramCommandSource(api, config.Telegram, clock, logs.CreateLogger<TelegramCommandSource>());
            }
        }

        return new CompositeNotifier(channels);
    }
}
