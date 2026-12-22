using Microsoft.Extensions.Logging;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;

namespace OrbBot.Adapters.Paper;

/// <summary>
/// Simulated order execution (spec section 4.5): fills at the option's last price plus slippage, against live prices, with no
/// broker and no money. It follows the same rules a real executor must: a limit order that does not become marketable within
/// its timeout is cancelled, a client order id is never acted on twice, and it only sells what it holds.
/// </summary>
public sealed class PaperOrderExecutor : IOrderExecutor, IRestorableExecutor
{
    private readonly IQuoteSource _quotes;
    private readonly PaperOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<PaperOrderExecutor> _logger;
    private readonly object _gate = new();
    private readonly Dictionary<string, OrderResult> _orders = new(StringComparer.Ordinal);
    private readonly HashSet<string> _inFlight = new(StringComparer.Ordinal);
    private readonly Dictionary<InstrumentRef, Position> _positions = [];

    /// <summary>Creates the executor.</summary>
    /// <param name="quotes">Where option prices come from.</param>
    /// <param name="options">Validated options.</param>
    /// <param name="clock">The clock, for limit-order timeouts.</param>
    /// <param name="logger">Logger.</param>
    public PaperOrderExecutor(IQuoteSource quotes, PaperOptions options, TimeProvider clock, ILogger<PaperOrderExecutor> logger)
    {
        ArgumentNullException.ThrowIfNull(quotes);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);
        _quotes = quotes;
        _options = options;
        _clock = clock;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<OrderResult> PlaceAsync(OrderRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        string id = request.ClientOrderId;
        string brokerId = BrokerIdFor(id);

        if (string.IsNullOrWhiteSpace(id))
        {
            return Refuse(id, brokerId, "An order needs a client order id.");
        }

        if (request.Type == OrderType.StopLimit)
        {
            return Refuse(id, brokerId, "The paper executor does not hold stop orders; the protective stop is for live orders.");
        }

        if (request.Lots < 1 || (request.Type == OrderType.Limit && request.LimitPrice is not > 0))
        {
            return Refuse(id, brokerId, "An order needs at least 1 lot, and a limit order needs a limit price.");
        }

        lock (_gate)
        {
            if (_orders.TryGetValue(id, out OrderResult? original))
            {
                return original with { IsDuplicate = true };
            }

            if (!_inFlight.Add(id))
            {
                return Refuse(id, brokerId, "This client order id is already being processed.") with { IsDuplicate = true };
            }
        }

        try
        {
            OrderResult result = await ExecuteAsync(request, brokerId, ct).ConfigureAwait(false);
            lock (_gate)
            {
                _orders[id] = result;
            }

            return result;
        }
        finally
        {
            lock (_gate)
            {
                _inFlight.Remove(id);
            }
        }
    }

    /// <inheritdoc />
    public Task<OrderResult?> FindAsync(string clientOrderId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(clientOrderId);
        lock (_gate)
        {
            return Task.FromResult(_orders.GetValueOrDefault(clientOrderId));
        }
    }

    /// <inheritdoc />
    public Task<OrderResult> CancelAsync(string brokerOrderId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(brokerOrderId);
        lock (_gate)
        {
            OrderResult? known = _orders.Values.FirstOrDefault(o => o.BrokerOrderId == brokerOrderId);
            return Task.FromResult(known is null
                ? new OrderResult(string.Empty, brokerOrderId, OrderStatus.Rejected, null, 0, "No such order.")
                : known with { Message = $"Nothing to cancel: the order is already {known.Status}." });
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Position>> GetOpenPositionsAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<Position>>(_positions.Values.Where(p => p.Lots > 0).ToArray());
        }
    }

    /// <inheritdoc />
    public void Restore(IEnumerable<Position> positions, IEnumerable<OrderResult> knownOrders)
    {
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(knownOrders);
        lock (_gate)
        {
            _positions.Clear();
            foreach (Position position in positions)
            {
                _positions[position.Contract.Instrument] = position;
            }

            _orders.Clear();
            foreach (OrderResult order in knownOrders)
            {
                _orders[order.ClientOrderId] = order;
            }
        }
    }

    private async Task<OrderResult> ExecuteAsync(OrderRequest request, string brokerId, CancellationToken ct)
    {
        string id = request.ClientOrderId;
        DateTimeOffset deadline = _clock.GetUtcNow() + request.FillTimeout;
        string waitingFor = "a price";

        while (true)
        {
            try
            {
                Quote quote = await _quotes.GetQuoteAsync(request.Contract.Instrument, ct).ConfigureAwait(false);
                decimal price = FillPriceFor(request, quote.LastTradedPrice);

                if (request.Type == OrderType.Market || IsMarketable(request, price))
                {
                    return Fill(request, brokerId, price);
                }

                waitingFor = $"the price to reach the limit {request.LimitPrice} (now {price})";
            }
            catch (MarketDataException ex)
            {
                _logger.LogWarning(ex, "Paper order {Order}: could not read the option price ({Failure})", id, ex.Failure);
                if (request.Type == OrderType.Market)
                {
                    return Refuse(id, brokerId, $"No option price available: {ex.Message}");
                }
            }

            if (_clock.GetUtcNow() >= deadline)
            {
                return new OrderResult(id, brokerId, OrderStatus.Unfilled, null, 0, $"Not filled within {request.FillTimeout.TotalSeconds:0} s waiting for {waitingFor}; cancelled.");
            }

            await Task.Delay(_options.PollInterval, _clock, ct).ConfigureAwait(false);
        }
    }

    private OrderResult Fill(OrderRequest request, string brokerId, decimal price)
    {
        string id = request.ClientOrderId;
        lock (_gate)
        {
            _positions.TryGetValue(request.Contract.Instrument, out Position? held);
            if (request.Side == OrderSide.Sell && (held is null || held.Lots < request.Lots))
            {
                return Refuse(id, brokerId, $"Cannot sell {request.Lots} lot(s): {held?.Lots ?? 0} held.");
            }

            _positions[request.Contract.Instrument] = request.Side == OrderSide.Buy
                ? Add(request.Contract, held, request.Lots, price)
                : new Position(held!.Contract, held.Lots - request.Lots, held.AveragePrice);
        }

        return new OrderResult(id, brokerId, OrderStatus.Filled, price, request.Lots, $"Filled {request.Side} {request.Lots} lot(s) at {price}.");
    }

    private static Position Add(Contract contract, Position? held, int lots, decimal price)
    {
        if (held is null || held.Lots == 0)
        {
            return new Position(contract, lots, price);
        }

        int total = held.Lots + lots;
        return new Position(contract, total, ((held.AveragePrice * held.Lots) + (price * lots)) / total);
    }

    /// <summary>A buy fills above the last price and a sell below it, then rounds to the tick size when it is known.</summary>
    private decimal FillPriceFor(OrderRequest request, decimal lastPrice)
    {
        decimal factor = request.Side == OrderSide.Buy ? 1 + (_options.SlippagePercent / 100m) : 1 - (_options.SlippagePercent / 100m);
        decimal raw = lastPrice * factor;
        decimal tick = request.Contract.TickSize;

        // Round against the trader: up for a buy, down for a sell. Without a tick size, to the paisa.
        if (tick > 0)
        {
            decimal ticks = raw / tick;
            return (request.Side == OrderSide.Buy ? Math.Ceiling(ticks) : Math.Floor(ticks)) * tick;
        }

        return Math.Round(raw, 2, request.Side == OrderSide.Buy ? MidpointRounding.ToPositiveInfinity : MidpointRounding.ToNegativeInfinity);
    }

    private static bool IsMarketable(OrderRequest request, decimal price) =>
        request.Side == OrderSide.Buy ? price <= request.LimitPrice : price >= request.LimitPrice;

    private static OrderResult Refuse(string clientOrderId, string brokerId, string message) =>
        new(clientOrderId, brokerId, OrderStatus.Rejected, null, 0, message);

    private static string BrokerIdFor(string clientOrderId) => "PAPER-" + clientOrderId;
}
