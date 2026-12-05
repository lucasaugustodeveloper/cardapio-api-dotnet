using Cardapio.Application.Persistence;
using Cardapio.Domain;

namespace Cardapio.Application.Orders;

/// <summary>
/// Persistence boundary for orders. Creation persists the order and all immutable item snapshots atomically.
/// State changes are conditional on the persisted state and must distinguish missing rows from concurrent conflicts.
/// </summary>
public interface IOrderRepository
{
    /// <summary>Verifies each referenced product is still sellable with the snapshotted name and price inside the write transaction.</summary>
    Task<OrderCreation> CreateOrderWithSnapshotsAsync(Order order, CancellationToken cancellationToken);
    Task<IReadOnlyList<OrderProductSnapshot>> GetOrderProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken);
    Task<OrderTrackingView?> GetTrackingAsync(Guid id, string trackingTokenHash, CancellationToken cancellationToken);
    Task<ParticipantOrderLookup?> FindParticipantForOrderAsync(Guid orderId, string participantTokenHash, CancellationToken cancellationToken);
    Task<OrderView?> GetAsync(Guid id, UserRole role, CancellationToken cancellationToken);
    Task<IReadOnlyList<OrderView>> ListAsync(UserRole role, CancellationToken cancellationToken);
    Task<OrderSummary> GetSummaryAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);
    Task<ApprovalsSummary> GetApprovalsSummaryAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    Task<PersistenceWrite<OrderView>> ChangeStatusIfCurrentAsync(
        Guid orderId, OrderStatus expectedStatus, OrderStatus targetStatus, Guid userId, UserRole role,
        DateTimeOffset changedAt, CancellationToken cancellationToken);

    Task<PersistenceWrite<OrderView>> CancelParticipantOrderIfCurrentAsync(
        Guid orderId, Guid participantId, OrderStatus expectedStatus, DateTimeOffset cancelledAt,
        CancellationToken cancellationToken);
}

public sealed record OrderProductSnapshot(Guid Id, string Name, int PriceCents, bool Available, bool Deleted);

/// <summary>Null means the order is absent; a null participant ID distinguishes a wrong token from a valid match.</summary>
public sealed record ParticipantOrderLookup(bool HasParticipant, Guid? MatchedParticipantId);

public enum OrderCreationStatus { Created, UnavailableProducts, TotalOutOfRange, Conflict }

/// <summary>Unexpected database failures propagate; only expected business and concurrent outcomes are represented here.</summary>
public sealed record OrderCreation(OrderCreationStatus Status, OrderView? Order = null,
    IReadOnlyList<Guid>? UnavailableProductIds = null);
