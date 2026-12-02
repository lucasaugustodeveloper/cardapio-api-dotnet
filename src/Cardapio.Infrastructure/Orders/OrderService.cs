using System.Data;
using Cardapio.Application.Orders;
using Cardapio.Application.Security;
using Cardapio.Application.Time;
using Cardapio.Domain;
using Cardapio.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Cardapio.Infrastructure.Orders;

public sealed class OrderService(CardapioDbContext database, IOpaqueTokenService tokens, IClock clock) : IOrderService
{
    public async Task<(OrderView Order, string TrackingToken)> CreateAsync(NewOrder input, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var productIds = input.Items.Select(item => item.ProductId).Distinct().ToArray();
        var products = await database.Products.AsNoTracking()
            .Where(product => productIds.Contains(product.Id))
            .ToDictionaryAsync(product => product.Id, cancellationToken);
        var unavailable = input.Items.Where(item => !products.TryGetValue(item.ProductId, out var product)
                || !product.Available || product.DeletedAt is not null)
            .Select(item => item.ProductId).Distinct().Order().ToArray();
        if (unavailable.Length != 0)
        {
            throw new OrderOperationException(400, "One or more products are unavailable.", unavailableProductIds: unavailable);
        }

        var priceInputs = input.Items.Select(item =>
        {
            if (!PriceCents.TryCreate(products[item.ProductId].PriceCents, out var price))
                throw new OrderOperationException(422, "Order total is outside the supported range.");
            return new OrderLinePriceInput(price, item.Quantity);
        }).ToArray();
        if (!OrderPricing.TryCalculate(priceInputs, out var totals))
            throw new OrderOperationException(422, "Order total is outside the supported range.");

        var now = clock.UtcNow;
        var trackingToken = tokens.Generate();
        var order = new Order
        {
            CustomerName = input.CustomerName.Trim(),
            Status = OrderStatus.PendingWaitress,
            SubtotalCents = totals.SubtotalCents,
            TotalCents = totals.TotalCents,
            TrackingTokenHash = tokens.Hash(trackingToken),
            CreatedAt = now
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

        database.Orders.Add(order);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (ToView(order, trackingToken), trackingToken);
    }

    public async Task<OrderTrackingView?> GetTrackingAsync(Guid id, string trackingToken, CancellationToken cancellationToken)
    {
        var order = await database.Orders.AsNoTracking().Include(value => value.Items)
            .SingleOrDefaultAsync(value => value.Id == id, cancellationToken);
        if (order is null || !tokens.Matches(trackingToken, order.TrackingTokenHash)) return null;
        return new OrderTrackingView(StatusName(order.Status), order.CreatedAt, order.TotalCents,
            order.Items.Select(ToItemView).ToArray());
    }

    public async Task<OrderView?> CancelByParticipantAsync(Guid id, string participantToken, CancellationToken cancellationToken)
    {
        var order = await database.Orders.AsNoTracking()
            .SingleOrDefaultAsync(value => value.Id == id, cancellationToken);
        if (order is null) return null;
        if (order.ParticipantId is null) throw new OrderOperationException(403, "Order does not belong to a table participant.");
        var participant = await database.TableOrderParticipants.AsNoTracking()
            .SingleOrDefaultAsync(value => value.Id == order.ParticipantId, cancellationToken);
        if (participant is null || !tokens.Matches(participantToken, participant.TokenHash))
            throw new OrderOperationException(401, "Invalid participant token.");
        if (order.Status is not (OrderStatus.PendingWaitress or OrderStatus.SentToKitchen))
            throw new OrderOperationException(409, "Order can no longer be cancelled by its participant.", "ORDER_CANCELLATION_CLOSED");

        var updated = await database.Orders.Where(value => value.Id == id && value.ParticipantId == participant.Id
                && (value.Status == OrderStatus.PendingWaitress || value.Status == OrderStatus.SentToKitchen))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(value => value.Status, OrderStatus.Cancelled)
                .SetProperty(value => value.CancelledAt, clock.UtcNow), cancellationToken);
        if (updated == 0) throw new OrderOperationException(409, "Order state changed concurrently.", "ORDER_STATE_CONFLICT");
        return await GetAsync(id, "OWNER", cancellationToken);
    }

    public async Task<IReadOnlyList<OrderView>> ListAsync(string role, CancellationToken cancellationToken)
    {
        var query = VisibleOrders(database.Orders.AsNoTracking(), role);
        var orders = await query.Include(order => order.Items).OrderByDescending(order => order.CreatedAt)
            .ThenBy(order => order.Id).ToArrayAsync(cancellationToken);
        return orders.Select(order => ToView(order)).ToArray();
    }

    public async Task<OrderView?> GetAsync(Guid id, string role, CancellationToken cancellationToken)
    {
        var order = await VisibleOrders(database.Orders.AsNoTracking(), role).Include(value => value.Items)
            .SingleOrDefaultAsync(value => value.Id == id, cancellationToken);
        return order is null ? null : ToView(order);
    }

    public async Task<OrderView?> ChangeStatusAsync(Guid id, string target, Guid userId, string role, CancellationToken cancellationToken)
    {
        if (!TryStatus(target, out var next)) throw new OrderOperationException(400, "Invalid order status.");
        var order = await database.Orders.AsNoTracking().SingleOrDefaultAsync(value => value.Id == id, cancellationToken);
        if (order is null) return null;
        if (!CanTarget(role, next))
            throw new OrderOperationException(403, "Profile cannot perform this order transition.");
        if (!CanTransition(order.Status, next))
            throw new OrderOperationException(409, "Order cannot transition to the requested status.", "INVALID_ORDER_TRANSITION");

        var now = clock.UtcNow;
        var updated = next switch
        {
            OrderStatus.SentToKitchen => await database.Orders.Where(value => value.Id == id && value.Status == order.Status)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(value => value.Status, next)
                    .SetProperty(value => value.ApprovedByUserId, userId)
                    .SetProperty(value => value.ApprovedByRole, role == "WAITER" ? UserRole.Waiter : role switch
                    {
                        "OWNER" => UserRole.Owner,
                        "MANAGER" => UserRole.Manager,
                        _ => UserRole.Kitchen
                    })
                    .SetProperty(value => value.ApprovedAt, now), cancellationToken),
            OrderStatus.Preparing => await database.Orders.Where(value => value.Id == id && value.Status == order.Status)
                .ExecuteUpdateAsync(setters => setters.SetProperty(value => value.Status, next).SetProperty(value => value.PreparingAt, now), cancellationToken),
            OrderStatus.Ready => await database.Orders.Where(value => value.Id == id && value.Status == order.Status)
                .ExecuteUpdateAsync(setters => setters.SetProperty(value => value.Status, next).SetProperty(value => value.ReadyAt, now), cancellationToken),
            OrderStatus.Delivered => await database.Orders.Where(value => value.Id == id && value.Status == order.Status)
                .ExecuteUpdateAsync(setters => setters.SetProperty(value => value.Status, next).SetProperty(value => value.DeliveredAt, now), cancellationToken),
            OrderStatus.Cancelled => await database.Orders.Where(value => value.Id == id && value.Status == order.Status)
                .ExecuteUpdateAsync(setters => setters.SetProperty(value => value.Status, next).SetProperty(value => value.CancelledAt, now), cancellationToken),
            _ => 0
        };
        if (updated == 0) throw new OrderOperationException(409, "Order state changed concurrently.", "ORDER_STATE_CONFLICT");
        return await GetAsync(id, "OWNER", cancellationToken);
    }

    public async Task<OrderSummary> GetSummaryAsync(DateTimeOffset? from, DateTimeOffset? to, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var range = ResolveRange(from, to, now);
        var period = await database.Orders.AsNoTracking().Where(order => order.CreatedAt >= range.From && order.CreatedAt < range.To)
            .Select(order => new { order.CreatedAt, order.ApprovedAt, order.PreparingAt, order.ReadyAt }).ToArrayAsync(cancellationToken);
        var global = await database.Orders.AsNoTracking().GroupBy(order => order.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() }).ToDictionaryAsync(value => value.Status, value => value.Count, cancellationToken);
        return new OrderSummary(range.From, range.To, period.Length,
            Count(global, OrderStatus.PendingWaitress), Count(global, OrderStatus.SentToKitchen), Count(global, OrderStatus.Preparing),
            AverageMilliseconds(period.Where(item => item.ApprovedAt.HasValue).Select(item => item.ApprovedAt!.Value - item.CreatedAt)),
            AverageMilliseconds(period.Where(item => item.ApprovedAt.HasValue && item.PreparingAt.HasValue).Select(item => item.PreparingAt!.Value - item.ApprovedAt!.Value)),
            AverageMilliseconds(period.Where(item => item.PreparingAt.HasValue && item.ReadyAt.HasValue).Select(item => item.ReadyAt!.Value - item.PreparingAt!.Value)));
    }

    public async Task<ApprovalsSummary> GetApprovalsSummaryAsync(DateTimeOffset? from, DateTimeOffset? to, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var range = ResolveRange(from, to, now);
        var approvals = await database.Orders.AsNoTracking()
            .Where(order => order.ApprovedAt >= range.From && order.ApprovedAt < range.To
                && order.ApprovedByRole == UserRole.Waiter && order.ApprovedByUserId != null)
            .GroupBy(order => order.ApprovedByUserId!.Value)
            .Select(group => new { WaiterId = group.Key, Approvals = group.Count() }).ToArrayAsync(cancellationToken);
        var ids = approvals.Select(item => item.WaiterId).ToArray();
        var names = await database.Users.AsNoTracking().Where(user => ids.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.Name, cancellationToken);
        var result = approvals.OrderByDescending(item => item.Approvals).ThenBy(item => item.WaiterId)
            .Select(item => new WaiterApprovalCount(item.WaiterId, names.GetValueOrDefault(item.WaiterId, ""), item.Approvals)).ToArray();
        return new ApprovalsSummary(range.From, range.To, result.Sum(item => item.Approvals), result);
    }

    private static IQueryable<Order> VisibleOrders(IQueryable<Order> orders, string role) => role switch
    {
        "WAITER" => orders.Where(order => order.Status == OrderStatus.PendingWaitress),
        "KITCHEN" => orders.Where(order => order.Status == OrderStatus.SentToKitchen || order.Status == OrderStatus.Preparing),
        _ => orders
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

    private static double? AverageMilliseconds(IEnumerable<TimeSpan> durations)
    {
        var values = durations.Select(value => value.TotalMilliseconds).ToArray();
        return values.Length == 0 ? null : values.Average();
    }

    private static int Count(IReadOnlyDictionary<OrderStatus, int> counts, OrderStatus status) => counts.GetValueOrDefault(status);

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

    private static string StatusName(OrderStatus status) => status switch
    {
        OrderStatus.PendingWaitress => "PENDING_WAITRESS",
        OrderStatus.SentToKitchen => "SENT_TO_KITCHEN",
        OrderStatus.Preparing => "PREPARING",
        OrderStatus.Ready => "READY",
        OrderStatus.Delivered => "DELIVERED",
        OrderStatus.Cancelled => "CANCELLED",
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };

    private static OrderView ToView(Order order, string? trackingToken = null) => new(order.Id, order.CustomerName,
        StatusName(order.Status), order.SubtotalCents, order.TotalCents, order.CreatedAt,
        order.Items.Select(ToItemView).ToArray(), trackingToken, order.ApprovedByUserId,
        order.ApprovedByRole?.ToString().ToUpperInvariant(), order.ApprovedAt, order.PreparingAt, order.ReadyAt,
        order.DeliveredAt, order.CancelledAt);

    private static OrderItemView ToItemView(OrderItem item) => new(item.ProductNameSnapshot, item.UnitPriceCents,
        item.Quantity, item.LineTotalCents);
}
