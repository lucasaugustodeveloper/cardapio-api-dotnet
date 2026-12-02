using Cardapio.Domain;
using System.Text.Json.Serialization;

namespace Cardapio.Application.Orders;

public sealed record NewOrder(string CustomerName, IReadOnlyList<NewOrderItem> Items);
public sealed record NewOrderItem(Guid ProductId, int Quantity);
public sealed record OrderItemView(string ProductName, int UnitPriceCents, int Quantity, int LineTotalCents)
{
    public decimal UnitPrice => UnitPriceCents / 100m;
}
public sealed record OrderView(Guid Id, string? CustomerName, string Status, int SubtotalCents, int TotalCents,
    DateTimeOffset CreatedAt, IReadOnlyList<OrderItemView> Items, string? TrackingToken = null,
    Guid? ApprovedByUserId = null, string? ApprovedByRole = null, DateTimeOffset? ApprovedAt = null,
    DateTimeOffset? PreparingAt = null, DateTimeOffset? ReadyAt = null, DateTimeOffset? DeliveredAt = null,
    DateTimeOffset? CancelledAt = null);
public sealed record OrderTrackingView(string Status, DateTimeOffset CreatedAt, int TotalCents,
    IReadOnlyList<OrderItemView> Items);
public sealed record OrderSummary(DateTimeOffset From, DateTimeOffset To, int TotalOrders, int PendingApprovalCount,
    int WaitingForPreparationCount, int PreparingCount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? AverageApprovalTimeMs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? AverageQueueTimeMs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? AveragePreparationTimeMs);
public sealed record WaiterApprovalCount(Guid WaiterId, string WaiterName, int Approvals);
public sealed record ApprovalsSummary(DateTimeOffset From, DateTimeOffset To, int TotalApprovals,
    IReadOnlyList<WaiterApprovalCount> Approvals);

public interface IOrderService
{
    Task<(OrderView Order, string TrackingToken)> CreateAsync(NewOrder input, CancellationToken cancellationToken);
    Task<OrderTrackingView?> GetTrackingAsync(Guid id, string trackingToken, CancellationToken cancellationToken);
    Task<OrderView?> CancelByParticipantAsync(Guid id, string participantToken, CancellationToken cancellationToken);
    Task<IReadOnlyList<OrderView>> ListAsync(string role, CancellationToken cancellationToken);
    Task<OrderView?> GetAsync(Guid id, string role, CancellationToken cancellationToken);
    Task<OrderView?> ChangeStatusAsync(Guid id, string status, Guid userId, string role, CancellationToken cancellationToken);
    Task<OrderSummary> GetSummaryAsync(DateTimeOffset? from, DateTimeOffset? to, DateTimeOffset now, CancellationToken cancellationToken);
    Task<ApprovalsSummary> GetApprovalsSummaryAsync(DateTimeOffset? from, DateTimeOffset? to, DateTimeOffset now, CancellationToken cancellationToken);
}

public sealed class OrderOperationException(int statusCode, string message, string? code = null,
    IReadOnlyList<Guid>? unavailableProductIds = null) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
    public string? Code { get; } = code;
    public IReadOnlyList<Guid>? UnavailableProductIds { get; } = unavailableProductIds;
}
