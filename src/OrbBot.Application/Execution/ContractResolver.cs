using Microsoft.Extensions.Logging;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;

namespace OrbBot.Application.Execution;

/// <summary>Finds the lot and tick size of an option. The catalog wins; the owner's configured sizes are the fallback.</summary>
public sealed class ContractResolver
{
    private readonly IInstrumentCatalog? _catalog;
    private readonly ExecutionOptions _options;
    private readonly ILogger<ContractResolver> _logger;

    /// <summary>Creates the resolver.</summary>
    /// <param name="catalog">The instrument catalog; null when none is configured.</param>
    /// <param name="options">Order settings, holding the fallback sizes.</param>
    /// <param name="logger">Logger.</param>
    public ContractResolver(IInstrumentCatalog? catalog, ExecutionOptions options, ILogger<ContractResolver> logger)
    {
        _catalog = catalog;
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Resolves an option's contract terms.</summary>
    /// <param name="option">The option.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The contract, or null when the lot size is not known from anywhere.</returns>
    public async Task<Contract?> ResolveAsync(InstrumentRef option, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(option);
        if (_catalog is not null)
        {
            try
            {
                return await _catalog.GetContractAsync(option, ct).ConfigureAwait(false);
            }
            catch (MarketDataException ex)
            {
                _logger.LogInformation("The catalog has no contract terms ({Reason}); trying Execution:LotSizes", ex.Message);
            }
        }

        return _options.LotSizes.TryGetValue(option.Underlying.Code, out int lot) && lot >= 1
            ? new Contract(option, lot, _options.OptionTickSize)
            : null;
    }
}
