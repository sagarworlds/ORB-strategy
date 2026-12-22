using Microsoft.Extensions.Logging;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;

namespace OrbBot.Application.Execution;

/// <summary>What the executor says is held, with a failure to read it reported rather than thrown.</summary>
public sealed class BrokerAccount
{
    private readonly IOrderExecutor _executor;
    private readonly ILogger<BrokerAccount> _logger;

    /// <summary>Creates the view.</summary>
    /// <param name="executor">The paper or broker executor.</param>
    /// <param name="logger">Logger.</param>
    public BrokerAccount(IOrderExecutor executor, ILogger<BrokerAccount> logger)
    {
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Reads the open positions.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The positions, or null when they could not be read.</returns>
    public async Task<IReadOnlyList<Position>?> PositionsAsync(CancellationToken ct)
    {
        try
        {
            return await _executor.GetOpenPositionsAsync(ct).ConfigureAwait(false);
        }
        catch (OrderExecutorException ex)
        {
            _logger.LogWarning(ex, "Could not read the open positions");
            return null;
        }
    }

    /// <summary>Reads how many lots of one instrument are held.</summary>
    /// <param name="instrument">The option.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The lots, or null when the positions could not be read.</returns>
    public async Task<int?> HeldLotsAsync(InstrumentRef instrument, CancellationToken ct)
    {
        IReadOnlyList<Position>? positions = await PositionsAsync(ct).ConfigureAwait(false);
        return positions?.Where(p => p.Contract.Instrument == instrument).Sum(p => p.Lots);
    }
}
