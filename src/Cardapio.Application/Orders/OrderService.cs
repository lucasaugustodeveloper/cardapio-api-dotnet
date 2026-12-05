using Cardapio.Application.Persistence;
using Cardapio.Application.Security;
using Cardapio.Application.Time;
using Cardapio.Domain;

namespace Cardapio.Application.Orders;

public sealed class OrderService(IOrderRepository repository, IOpaqueTokenService tokens, IClock clock) : IOrderService
{
    public async Task<(OrderView Order, string TrackingToken)> CreateAsync(NewOrder input, CancellationToken cancellationToken)
    {
        var productIds = input.Items.Select(item => item.ProductId).Distinct().ToArray();
        var products = (await repository.GetOrderProductsAsync(productIds, cancellationToken))
            .ToDictionary(product => product.Id);
        var unavailable = input.Items.Where(item => !products.TryGetValue(item.ProductId, out var product)
                || !product.Available || product.Deleted)
            .Select(item => item.ProductId).Distinct().Order().ToArray();
        if (unavailable.Length != 0)
            throw new OrderOperationException(400, "One or more products are unavailable.", unavailableProductIds: unavailable);

        var prices = input.Items.Select(item =>
        {
            if (!PriceCents.TryCreate(products[item.ProductId].PriceCents, out var price))
                throw new OrderOperationException(422, "Order total is outside the supported range.");
            return new OrderLinePriceInput(price, item.Quantity);
        }).ToArray();
        if (!OrderPricing.TryCalculate(prices, out var totals))
            throw new OrderOperationException(422, "Order total is outside the supported range.");

        var trackingToken = tokens.Generate();
        var order = new Order
        {
            CustomerName = input.CustomerName.Trim(),
            Status = OrderStatus.PendingWaitress,
            SubtotalCents = totals.SubtotalCents,
            TotalCents = totals.TotalCents,
            TrackingTokenHash = tokens.Hash(trackingToken),
            CreatedAt = clock.UtcNow
        };
        for (var index = 0; index < input.Items.Count; index++)
        {
            var item = input.Items[index];
            var product = products[item.ProductId];
            var priced = totals.Items[index];
            order.Items.Add(new OrderItem
            {
                ProductId = product.Id,
                ProductNameSnapshot = product.Name,
                UnitPriceCents = priced.UnitPriceCents,
                Quantity = item.Quantity,
                LineTotalCents = priced.LineTotalCents
            });
        }

        var result = await repository.CreateOrderWithSnapshotsAsync(order, cancellationToken);
        return result.Status switch
        {
            OrderCreationStatus.Created when result.Order is not null => (result.Order with { TrackingToken = trackingToken }, trackingToken),
            OrderCreationStatus.UnavailableProducts => throw new OrderOperationException(400,
                "One or more products are unavailable.", unavailableProductIds: result.UnavailableProductIds),
            OrderCreationStatus.TotalOutOfRange => throw new OrderOperationException(422,
                "Order total is outside the supported range."),
            OrderCreationStatus.Conflict => throw new OrderOperationException(409, "Order state changed concurrently.", "ORDER_STATE_CONFLICT"),
            _ => throw new InvalidOperationException("Invalid order creation result.")
        };
    }

    public Task<OrderTrackingView?> GetTrackingAsync(Guid id, string trackingToken, CancellationToken cancellationToken) =>
        repository.GetTrackingAsync(id, tokens.Hash(trackingToken), cancellationToken);

    public async Task<OrderView?> CancelByParticipantAsync(Guid id, string participantToken, CancellationToken cancellationToken)
    {
        var order = await repository.GetAsync(id, UserRole.Owner, cancellationToken);
        if (order is null) return null;
        var participant = await repository.FindParticipantForOrderAsync(id, tokens.Hash(participantToken), cancellationToken);
        if (participant is null) return null;
        if (!participant.HasParticipant)
            throw new OrderOperationException(403, "Order does not belong to a table participant.");
        if (participant.MatchedParticipantId is not Guid participantId)
            throw new OrderOperationException(401, "Invalid participant token.");
        var current = ParseStatus(order.Status);
        if (current is not (OrderStatus.PendingWaitress or OrderStatus.SentToKitchen))
            throw new OrderOperationException(409, "Order can no longer be cancelled by its participant.", "ORDER_CANCELLATION_CLOSED");
        var result = await repository.CancelParticipantOrderIfCurrentAsync(id, participantId, current, clock.UtcNow, cancellationToken);
        return result.Result switch
        {
            PersistenceWriteResult.Applied => result.Value ?? throw new InvalidOperationException("Missing cancelled order."),
            PersistenceWriteResult.NotFound => null,
            PersistenceWriteResult.Conflict => throw new OrderOperationException(409, "Order state changed concurrently.", "ORDER_STATE_CONFLICT"),
            _ => throw new InvalidOperationException("Unknown cancellation result.")
        };
    }

    public Task<IReadOnlyList<OrderView>> ListAsync(string role, CancellationToken cancellationToken) =>
        repository.ListAsync(ParseRole(role), cancellationToken);

    public Task<OrderView?> GetAsync(Guid id, string role, CancellationToken cancellationToken) =>
        repository.GetAsync(id, ParseRole(role), cancellationToken);

    public async Task<OrderView?> ChangeStatusAsync(Guid id, string status, Guid userId, string role, CancellationToken cancellationToken)
    {
        if (!TryStatus(status, out var next)) throw new OrderOperationException(400, "Invalid order status.");
        var order = await repository.GetAsync(id, UserRole.Owner, cancellationToken);
        if (order is null) return null;
        if (!CanTarget(role, next))
            throw new OrderOperationException(403, "Profile cannot perform this order transition.");
        var current = ParseStatus(order.Status);
        if (!CanTransition(current, next))
            throw new OrderOperationException(409, "Order cannot transition to the requested status.", "INVALID_ORDER_TRANSITION");

        var result = await repository.ChangeStatusIfCurrentAsync(id, current, next, userId, ParseRole(role), clock.UtcNow, cancellationToken);
        return result.Result switch
        {
            PersistenceWriteResult.Applied => result.Value ?? throw new InvalidOperationException("Missing updated order."),
            PersistenceWriteResult.NotFound => null,
            PersistenceWriteResult.Conflict => throw new OrderOperationException(409, "Order state changed concurrently.", "ORDER_STATE_CONFLICT"),
            _ => throw new InvalidOperationException("Unknown order status result.")
        };
    }

    public Task<OrderSummary> GetSummaryAsync(DateTimeOffset? from, DateTimeOffset? to, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var range = ResolveRange(from, to, now);
        return repository.GetSummaryAsync(range.From, range.To, cancellationToken);
    }

    public Task<ApprovalsSummary> GetApprovalsSummaryAsync(DateTimeOffset? from, DateTimeOffset? to, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var range = ResolveRange(from, to, now);
        return repository.GetApprovalsSummaryAsync(range.From, range.To, cancellationToken);
    }

    private static UserRole ParseRole(string role) => role switch
    {
        "OWNER" => UserRole.Owner,
        "MANAGER" => UserRole.Manager,
        "WAITER" => UserRole.Waiter,
        "KITCHEN" => UserRole.Kitchen,
        _ => UserRole.Owner
    };

    private static bool CanTransition(OrderStatus current, OrderStatus next) =>
        (current, next) is (OrderStatus.PendingWaitress, OrderStatus.SentToKitchen or OrderStatus.Cancelled)
            or (OrderStatus.SentToKitchen, OrderStatus.Preparing or OrderStatus.Cancelled)
            or (OrderStatus.Preparing, OrderStatus.Ready)
            or (OrderStatus.Ready, OrderStatus.Delivered);

    private static bool CanTarget(string role, OrderStatus next) => next switch
    {
        OrderStatus.PendingWaitress => true,
        OrderStatus.SentToKitchen or OrderStatus.Cancelled => role is "OWNER" or "MANAGER" or "WAITER",
        OrderStatus.Preparing or OrderStatus.Ready => role is "OWNER" or "MANAGER" or "KITCHEN",
        OrderStatus.Delivered => role == "WAITER",
        _ => false
    };

    private static (DateTimeOffset From, DateTimeOffset To) ResolveRange(DateTimeOffset? from, DateTimeOffset? to, DateTimeOffset now)
    {
        if (from.HasValue && to.HasValue) return (from.Value, to.Value);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var startLocal = new DateTimeOffset(local.Year, local.Month, local.Day, 0, 0, 0, zone.GetUtcOffset(local.DateTime));
        return (startLocal, startLocal.AddDays(1));
    }

    private static OrderStatus ParseStatus(string status)
    {
        if (TryStatus(status, out var parsed)) return parsed;
        throw new InvalidOperationException("Unknown persisted order status.");
    }

    private static bool TryStatus(string status, out OrderStatus result)
    {
        result = status switch
        {
            "PENDING_WAITRESS" => OrderStatus.PendingWaitress,
            "SENT_TO_KITCHEN" => OrderStatus.SentToKitchen,
            "PREPARING" => OrderStatus.Preparing,
            "READY" => OrderStatus.Ready,
            "DELIVERED" => OrderStatus.Delivered,
            "CANCELLED" => OrderStatus.Cancelled,
            _ => (OrderStatus)(-1)
        };
        return Enum.IsDefined(result);
    }
}
