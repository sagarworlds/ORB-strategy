using OrbBot.Core.Domain;
using OrbBot.Core.Ports;

namespace OrbBot.Application.Tests.Live;

/// <summary>
/// A broker account in memory, with the ways a real one misbehaves. It records every call in <see cref="Log"/> and every
/// moment at which the bot could have been left short in <see cref="Hazards"/>.
/// </summary>
internal sealed class FakeBroker(ScriptedQuotes quotes) : IOrderExecutor
{
    private readonly Dictionary<string, OrderResult> _orders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, OrderRequest> _requests = new(StringComparer.Ordinal);
    private int _next;

    public List<string> Log { get; } = [];

    /// <summary>Gets sales of more than is held, and sales made while a stop for the same lots was still resting.</summary>
    public List<string> Hazards { get; } = [];

    public List<OrderRequest> Placed { get; } = [];

    public int Held { get; private set; }

    /// <summary>Gets how many index prices had been read when the first protective stop was sent.</summary>
    public int? IndexReadsBeforeStop { get; private set; }

    /// <summary>Buy orders are filled but the answer is lost.</summary>
    public bool LoseEntryAnswer { get; set; }

    /// <summary>Lookups cannot tell what became of an order.</summary>
    public bool LookupsFail { get; set; }

    public bool CancelsFail { get; set; }

    public bool PositionsFail { get; set; }

    public bool RejectStops { get; set; }

    public OrderRequest? RestingStop => _orders.Where(o => o.Value.Status == OrderStatus.Working).Select(o => _requests[o.Key]).SingleOrDefault();

    /// <summary>The owner sells at the broker's own screen.</summary>
    public void CloseByHand(int? lots = null) => Held -= lots ?? Held;

    /// <summary>The process dies after the broker has taken the buy, before any answer arrives.</summary>
    public bool CrashAfterTakingEntry { get; set; }

    /// <summary>The process dies before the broker ever receives the sale.</summary>
    public bool CrashBeforeTakingSale { get; set; }

    /// <summary>The broker takes back a stop it had accepted.</summary>
    public void RejectRestingStop()
    {
        (string id, OrderResult order) = _orders.Single(o => o.Value.Status == OrderStatus.Working);
        _orders[id] = order with { Status = OrderStatus.Rejected, Message = "rejected by the exchange" };
    }

    /// <summary>Market sales are filled but the answer is lost.</summary>
    public bool LoseSaleAnswer { get; set; }

    /// <summary>Gets positions in the account that are the owner's, not the bot's.</summary>
    public List<Position> OwnersPositions { get; } = [];

    /// <summary>The resting stop triggers and fills at its limit.</summary>
    public void TriggerStop()
    {
        (string id, OrderResult order) = _orders.Single(o => o.Value.Status == OrderStatus.Working);
        OrderRequest request = _requests[id];
        Held -= request.Lots;
        _orders[id] = order with { Status = OrderStatus.Filled, FillPrice = request.LimitPrice, FilledLots = request.Lots, Message = "triggered" };
    }

    public async Task<OrderResult> PlaceAsync(OrderRequest request, CancellationToken ct)
    {
        if (_orders.TryGetValue(request.ClientOrderId, out OrderResult? known))
        {
            Hazards.Add($"sent {request.ClientOrderId} twice");
            return known with { IsDuplicate = true };
        }

        if (request.Side == OrderSide.Sell && request.Type == OrderType.Market && CrashBeforeTakingSale)
        {
            throw new OperationCanceledException("the process stopped");
        }

        string brokerId = $"B{++_next}";
        Placed.Add(request);
        Log.Add($"place {request.Side} {request.Type} {request.Lots}");
        _requests[request.ClientOrderId] = request;

        if (request.Type == OrderType.StopLimit)
        {
            IndexReadsBeforeStop ??= quotes.IndexCalls;
            return Keep(RejectStops
                ? new OrderResult(request.ClientOrderId, brokerId, OrderStatus.Rejected, null, 0, "trigger above the market")
                : new OrderResult(request.ClientOrderId, brokerId, OrderStatus.Working, null, 0, "resting"));
        }

        if (request.Side == OrderSide.Sell)
        {
            if (request.Lots > Held)
            {
                Hazards.Add($"sold {request.Lots} holding {Held}");
            }

            if (RestingStop is not null)
            {
                Hazards.Add("sold while a stop was resting");
            }
        }

        decimal price = request.LimitPrice ?? (await quotes.GetQuoteAsync(request.Contract.Instrument, ct)).LastTradedPrice;
        Held += request.Side == OrderSide.Buy ? request.Lots : -request.Lots;
        OrderResult result = Keep(new OrderResult(request.ClientOrderId, brokerId, OrderStatus.Filled, price, request.Lots, "filled"));
        if (request.Side == OrderSide.Buy && CrashAfterTakingEntry)
        {
            throw new OperationCanceledException("the process stopped");
        }

        bool lost = request.Side == OrderSide.Buy ? LoseEntryAnswer : LoseSaleAnswer;
        return lost
            ? new OrderResult(request.ClientOrderId, string.Empty, OrderStatus.Unknown, null, 0, "the connection dropped")
            : result;
    }

    public Task<OrderResult?> FindAsync(string clientOrderId, CancellationToken ct)
    {
        if (LookupsFail)
        {
            return Task.FromResult<OrderResult?>(new OrderResult(clientOrderId, string.Empty, OrderStatus.Unknown, null, 0, "no answer"));
        }

        return Task.FromResult(_orders.GetValueOrDefault(clientOrderId));
    }

    public Task<OrderResult> CancelAsync(string brokerOrderId, CancellationToken ct)
    {
        Log.Add("cancel");
        (string id, OrderResult order) = _orders.Single(o => o.Value.BrokerOrderId == brokerOrderId);
        if (CancelsFail && order.Status == OrderStatus.Working)
        {
            return Task.FromResult(order with { Message = "cancel not accepted" });
        }

        if (order.Status == OrderStatus.Working)
        {
            _orders[id] = order with { Status = OrderStatus.Cancelled, Message = "cancelled" };
        }

        return Task.FromResult(_orders[id]);
    }

    public Task<IReadOnlyList<Position>> GetOpenPositionsAsync(CancellationToken ct)
    {
        if (PositionsFail)
        {
            throw new OrderExecutorException("the broker did not answer");
        }

        return Task.FromResult<IReadOnlyList<Position>>(Held > 0 ? [.. OwnersPositions, new Position(Placed[0].Contract, Held, 183.45m)] : [.. OwnersPositions]);
    }

    private OrderResult Keep(OrderResult result) => _orders[result.ClientOrderId] = result;
}
