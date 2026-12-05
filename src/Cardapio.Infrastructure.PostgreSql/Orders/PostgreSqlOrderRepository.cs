using System.Data;
using Cardapio.Application.Orders;
using Cardapio.Application.Persistence;
using Cardapio.Domain;
using Cardapio.Infrastructure.PostgreSql.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Cardapio.Infrastructure.PostgreSql.Orders;

public sealed class PostgreSqlOrderRepository(PostgreSqlDbContext database) : IOrderRepository
{
    public async Task<IReadOnlyList<OrderProductSnapshot>> GetOrderProductsAsync(
        IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) =>
        await database.Products.AsNoTracking().Where(product => productIds.Contains(product.Id))
            .Select(product => new OrderProductSnapshot(product.Id, product.Name, product.PriceCents,
                product.Available, product.DeletedAt != null)).ToArrayAsync(cancellationToken);

    public async Task<OrderCreation> CreateOrderWithSnapshotsAsync(Order order, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var ids = order.Items.Select(item => item.ProductId!.Value).Distinct().ToArray();
        var products = await database.Products.AsNoTracking().Where(product => ids.Contains(product.Id))
            .ToDictionaryAsync(product => product.Id, cancellationToken);
        var unavailable = order.Items.Where(item => !products.TryGetValue(item.ProductId!.Value, out var product)
                || !product.Available || product.DeletedAt is not null)
            .Select(item => item.ProductId!.Value).Distinct().Order().ToArray();
        if (unavailable.Length != 0)
            return new OrderCreation(OrderCreationStatus.UnavailableProducts, UnavailableProductIds: unavailable);

        if (order.Items.Any(item =>
                item.ProductNameSnapshot != products[item.ProductId!.Value].Name
                || item.UnitPriceCents != products[item.ProductId.Value].PriceCents))
            return new OrderCreation(OrderCreationStatus.Conflict);

        var priceInputs = order.Items.Select(item =>
            PriceCents.TryCreate(item.UnitPriceCents, out var price)
                ? new OrderLinePriceInput(price, item.Quantity)
                : default).ToArray();
        if (!OrderPricing.TryCalculate(priceInputs, out var totals)
            || order.SubtotalCents != totals.SubtotalCents || order.TotalCents != totals.TotalCents)
            return new OrderCreation(OrderCreationStatus.TotalOutOfRange);

        database.Orders.Add(order);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new OrderCreation(OrderCreationStatus.Created, ToView(order));
    }

    public async Task<OrderTrackingView?> GetTrackingAsync(Guid id, string trackingTokenHash, CancellationToken cancellationToken)
    {
        var order = await database.Orders.AsNoTracking().Include(value => value.Items)
            .SingleOrDefaultAsync(value => value.Id == id && value.TrackingTokenHash == trackingTokenHash,
                cancellationToken);
        return order is null ? null : new OrderTrackingView(StatusName(order.Status), order.CreatedAt, order.TotalCents,
            order.Items.Select(ToItemView).ToArray());
    }

    public async Task<ParticipantOrderLookup?> FindParticipantForOrderAsync(
        Guid orderId, string participantTokenHash, CancellationToken cancellationToken)
    {
        var order = await database.Orders.AsNoTracking().Where(value => value.Id == orderId)
            .Select(value => new { value.ParticipantId }).SingleOrDefaultAsync(cancellationToken);
        if (order is null) return null;
        if (order.ParticipantId is not Guid participantId) return new ParticipantOrderLookup(false, null);
        var matches = await database.TableOrderParticipants.AsNoTracking()
            .AnyAsync(value => value.Id == participantId && value.TokenHash == participantTokenHash, cancellationToken);
        return new ParticipantOrderLookup(true, matches ? participantId : null);
    }

    public async Task<IReadOnlyList<OrderView>> ListAsync(UserRole role, CancellationToken cancellationToken)
    {
        var orders = await VisibleOrders(database.Orders.AsNoTracking(), role).Include(order => order.Items)
            .OrderByDescending(order => order.CreatedAt).ThenBy(order => order.Id).ToArrayAsync(cancellationToken);
        return orders.Select(ToView).ToArray();
    }

    public async Task<OrderView?> GetAsync(Guid id, UserRole role, CancellationToken cancellationToken)
    {
        var order = await VisibleOrders(database.Orders.AsNoTracking(), role).Include(value => value.Items)
            .SingleOrDefaultAsync(value => value.Id == id, cancellationToken);
        return order is null ? null : ToView(order);
    }

    public async Task<PersistenceWrite<OrderView>> ChangeStatusIfCurrentAsync(
        Guid orderId, OrderStatus expectedStatus, OrderStatus targetStatus, Guid userId, UserRole role,
        DateTimeOffset changedAt, CancellationToken cancellationToken)
    {
        var query = database.Orders.Where(value => value.Id == orderId && value.Status == expectedStatus);
        var updated = targetStatus switch
        {
            OrderStatus.SentToKitchen => await query.ExecuteUpdateAsync(setters => setters
                .SetProperty(value => value.Status, targetStatus)
                .SetProperty(value => value.ApprovedByUserId, userId)
                .SetProperty(value => value.ApprovedByRole, role)
                .SetProperty(value => value.ApprovedAt, changedAt), cancellationToken),
            OrderStatus.Preparing => await query.ExecuteUpdateAsync(setters => setters
                .SetProperty(value => value.Status, targetStatus)
                .SetProperty(value => value.PreparingAt, changedAt), cancellationToken),
            OrderStatus.Ready => await query.ExecuteUpdateAsync(setters => setters
                .SetProperty(value => value.Status, targetStatus)
                .SetProperty(value => value.ReadyAt, changedAt), cancellationToken),
            OrderStatus.Delivered => await query.ExecuteUpdateAsync(setters => setters
                .SetProperty(value => value.Status, targetStatus)
                .SetProperty(value => value.DeliveredAt, changedAt), cancellationToken),
            OrderStatus.Cancelled => await query.ExecuteUpdateAsync(setters => setters
                .SetProperty(value => value.Status, targetStatus)
                .SetProperty(value => value.CancelledAt, changedAt), cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(targetStatus))
        };
        if (updated == 0) return await MissingOrConflictAsync(orderId, cancellationToken);
        return new PersistenceWrite<OrderView>(PersistenceWriteResult.Applied,
            await GetAsync(orderId, UserRole.Owner, cancellationToken));
    }

    public async Task<PersistenceWrite<OrderView>> CancelParticipantOrderIfCurrentAsync(
        Guid orderId, Guid participantId, OrderStatus expectedStatus, DateTimeOffset cancelledAt,
        CancellationToken cancellationToken)
    {
        var updated = await database.Orders.Where(value => value.Id == orderId && value.ParticipantId == participantId
                && value.Status == expectedStatus)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(value => value.Status, OrderStatus.Cancelled)
                .SetProperty(value => value.CancelledAt, cancelledAt), cancellationToken);
        if (updated == 0) return await MissingOrConflictAsync(orderId, cancellationToken);
        return new PersistenceWrite<OrderView>(PersistenceWriteResult.Applied,
            await GetAsync(orderId, UserRole.Owner, cancellationToken));
    }

    public async Task<OrderSummary> GetSummaryAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var fromUtc = from.ToUniversalTime();
        var toUtc = to.ToUniversalTime();
        var period = await database.Orders.AsNoTracking().Where(order => order.CreatedAt >= fromUtc && order.CreatedAt < toUtc)
            .Select(order => new { order.CreatedAt, order.ApprovedAt, order.PreparingAt, order.ReadyAt })
            .ToArrayAsync(cancellationToken);
        var global = await database.Orders.AsNoTracking().GroupBy(order => order.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToDictionaryAsync(value => value.Status, value => value.Count, cancellationToken);
        return new OrderSummary(from, to, period.Length,
            global.GetValueOrDefault(OrderStatus.PendingWaitress), global.GetValueOrDefault(OrderStatus.SentToKitchen),
            global.GetValueOrDefault(OrderStatus.Preparing),
            AverageMilliseconds(period.Where(item => item.ApprovedAt.HasValue)
                .Select(item => item.ApprovedAt!.Value - item.CreatedAt)),
            AverageMilliseconds(period.Where(item => item.ApprovedAt.HasValue && item.PreparingAt.HasValue)
                .Select(item => item.PreparingAt!.Value - item.ApprovedAt!.Value)),
            AverageMilliseconds(period.Where(item => item.PreparingAt.HasValue && item.ReadyAt.HasValue)
                .Select(item => item.ReadyAt!.Value - item.PreparingAt!.Value)));
    }

    public async Task<ApprovalsSummary> GetApprovalsSummaryAsync(DateTimeOffset from, DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        var fromUtc = from.ToUniversalTime();
        var toUtc = to.ToUniversalTime();
        var approvals = await database.Orders.AsNoTracking()
            .Where(order => order.ApprovedAt >= fromUtc && order.ApprovedAt < toUtc
                && order.ApprovedByRole == UserRole.Waiter && order.ApprovedByUserId != null)
            .GroupBy(order => order.ApprovedByUserId!.Value)
            .Select(group => new { WaiterId = group.Key, Approvals = group.Count() }).ToArrayAsync(cancellationToken);
        var ids = approvals.Select(item => item.WaiterId).ToArray();
        var names = await database.Users.AsNoTracking().Where(user => ids.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.Name, cancellationToken);
        var result = approvals.OrderByDescending(item => item.Approvals).ThenBy(item => item.WaiterId)
            .Select(item => new WaiterApprovalCount(item.WaiterId, names.GetValueOrDefault(item.WaiterId, ""), item.Approvals))
            .ToArray();
        return new ApprovalsSummary(from, to, result.Sum(item => item.Approvals), result);
    }

    private async Task<PersistenceWrite<OrderView>> MissingOrConflictAsync(Guid id, CancellationToken cancellationToken) =>
        new(await database.Orders.AsNoTracking().AnyAsync(order => order.Id == id, cancellationToken)
            ? PersistenceWriteResult.Conflict : PersistenceWriteResult.NotFound);

    private static IQueryable<Order> VisibleOrders(IQueryable<Order> orders, UserRole role) => role switch
    {
        UserRole.Waiter => orders.Where(order => order.Status == OrderStatus.PendingWaitress),
        UserRole.Kitchen => orders.Where(order => order.Status == OrderStatus.SentToKitchen || order.Status == OrderStatus.Preparing),
        _ => orders
    };

    private static double? AverageMilliseconds(IEnumerable<TimeSpan> durations)
    {
        var values = durations.Select(value => value.TotalMilliseconds).ToArray();
        return values.Length == 0 ? null : values.Average();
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

    private static OrderView ToView(Order order) => new(order.Id, order.CustomerName,
        StatusName(order.Status), order.SubtotalCents, order.TotalCents, order.CreatedAt,
        order.Items.Select(ToItemView).ToArray(), null, order.ApprovedByUserId,
        order.ApprovedByRole?.ToString().ToUpperInvariant(), order.ApprovedAt, order.PreparingAt, order.ReadyAt,
        order.DeliveredAt, order.CancelledAt);

    private static OrderItemView ToItemView(OrderItem item) => new(item.ProductNameSnapshot, item.UnitPriceCents,
        item.Quantity, item.LineTotalCents);
}
