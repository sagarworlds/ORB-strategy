using Microsoft.Extensions.Logging;
using OrbBot.Core.Domain;
using OrbBot.Core.Engines;
using OrbBot.Core.Ports;
using OrbBot.Core.Settings;

namespace OrbBot.Application.Live;

/// <summary>
/// Picks the option for a signal and reads its price (spec sections 3.1 and 3.8). A problem here never stops the alert:
/// trade management is on the index, so the alert goes out with the index levels and says what is missing.
/// </summary>
public sealed class OptionPlanner
{
    private readonly IInstrumentCatalog? _catalog;
    private readonly IQuoteSource _quotes;
    private readonly OrbSettings _settings;
    private readonly ILogger<OptionPlanner> _logger;

    /// <summary>Creates the planner.</summary>
    /// <param name="catalog">The instrument catalog; null when none is configured.</param>
    /// <param name="quotes">Where option prices come from.</param>
    /// <param name="settings">Strategy settings.</param>
    /// <param name="logger">Logger.</param>
    public OptionPlanner(IInstrumentCatalog? catalog, IQuoteSource quotes, OrbSettings settings, ILogger<OptionPlanner> logger)
    {
        ArgumentNullException.ThrowIfNull(quotes);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);
        _catalog = catalog;
        _quotes = quotes;
        _settings = settings;
        _logger = logger;
    }

    /// <summary>Plans the option for a signal.</summary>
    /// <param name="signal">The signal.</param>
    /// <param name="tradeDate">The trade date.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The plan, possibly with something unavailable and why.</returns>
    public async Task<OptionPlan> PlanAsync(Signal signal, DateOnly tradeDate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(signal);
        if (_catalog is null)
        {
            return new OptionPlan(null, null, null, "no instrument catalog is configured");
        }

        InstrumentRef option;
        try
        {
            DateOnly expiry = await _catalog.GetNearestExpiryAsync(signal.Underlying, tradeDate, ct).ConfigureAwait(false);
            IReadOnlyList<decimal> strikes = await _catalog.GetStrikesAsync(signal.Underlying, expiry, ct).ConfigureAwait(false);

            StrikeSelection selection = StrikeSelector.Select(signal.Direction, signal.EntryLevel, strikes, _settings.ItmDepth);
            if (selection is not StrikeSelected selected)
            {
                return new OptionPlan(null, null, null, ((StrikeUnavailable)selection).Reason);
            }

            option = InstrumentRef.Option(signal.Underlying, expiry, selected.Strike, signal.Direction.OptionRight());
        }
        catch (MarketDataException ex)
        {
            string code = signal.Underlying.Code;
            _logger.LogWarning(ex, "Could not select an option for {Underlying}", code);
            return new OptionPlan(null, null, null, ex.Message);
        }

        // Lot size is not needed for an alert, so a catalog that cannot give it (the Fyers option chain cannot) must not stop pricing.
        Contract? contract = null;
        try
        {
            contract = await _catalog.GetContractAsync(option, ct).ConfigureAwait(false);
        }
        catch (MarketDataException ex)
        {
            _logger.LogInformation("No contract terms for the selected option: {Reason}", ex.Message);
        }

        try
        {
            Quote quote = await _quotes.GetQuoteAsync(option, ct).ConfigureAwait(false);
            PremiumEstimates estimates = PremiumEstimator.ForSignal(signal, quote.LastTradedPrice, quote.Delta, _settings.DefaultDelta);
            return new OptionPlan(option, contract, estimates, null);
        }
        catch (MarketDataException ex)
        {
            string code = signal.Underlying.Code;
            _logger.LogWarning(ex, "Could not price the option for {Underlying}", code);
            return new OptionPlan(option, contract, null, ex.Message);
        }
    }
}
