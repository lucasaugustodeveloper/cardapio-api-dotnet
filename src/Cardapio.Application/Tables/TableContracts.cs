using System.Text.Json.Serialization;

namespace Cardapio.Application.Tables;

public sealed record TableListItem(Guid Id, string Label, bool Active, DateTimeOffset CreatedAt, DateTimeOffset? UpdatedAt, DateTimeOffset? LastClosedAt);
public sealed record NewTable(string Label);
public sealed record CreatedTable(Guid Id, string Label, string MenuUrl);
public sealed record TableSessionJoin(string TableToken, string Name);
public sealed record JoinedTableSession(Guid SessionId, Guid ParticipantId, string ParticipantToken, int Revision);
public sealed record TableFilters(bool? Active, DateTimeOffset? From, DateTimeOffset? To);
public sealed record TableBasketItem(Guid Id, Guid ProductId, string ProductName, int Quantity, string? Observation, long LineTotalCents);
public sealed record TableParticipantView(Guid Id, string Name, string? Observation, IReadOnlyList<TableBasketItem> Basket);
public sealed record TableSessionView(Guid Id, Guid TableId, Guid AccountId, int Revision,
    IReadOnlyList<TableParticipantView> Participants, IReadOnlyList<TableOrderView> Orders, long BasketTotalCents);
public sealed record AddTableItem(Guid ProductId, int Quantity, string? Observation);
public sealed record TableOrderItemView(Guid? ParticipantId, string? ParticipantName, string ProductName,
    int UnitPriceCents, int Quantity, string? Observation, int LineTotalCents)
{
    public decimal UnitPrice => UnitPriceCents / 100m;
}
public sealed record TableOrderView(Guid Id, string? CustomerName, string Status, int SubtotalCents, int TotalCents,
    DateTimeOffset CreatedAt, IReadOnlyList<TableOrderItemView> Items, string? TrackingToken = null,
    Guid? ApprovedByUserId = null, string? ApprovedByRole = null, DateTimeOffset? ApprovedAt = null,
    DateTimeOffset? PreparingAt = null, DateTimeOffset? ReadyAt = null, DateTimeOffset? DeliveredAt = null,
    DateTimeOffset? CancelledAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Confirmed = null);
public sealed record TableOrdersView(IReadOnlyList<TableOrderView> Orders, long TotalCents);
public sealed record TableBatchResult(int AffectedCount);
public sealed record TableAccountView(Guid AccountId, string Status, long TotalCents, IReadOnlyList<TableOrderView> Orders,
    IReadOnlyList<TablePersonTotal>? TotalsByPerson = null);
public sealed record TablePersonTotal(Guid ParticipantId, string ParticipantName, long TotalCents);
public sealed record TableAccountCloseRequestView(Guid TableId, Guid AccountId, string TableLabel, DateTimeOffset RequestedAt, long TotalCents);

public sealed class TableOperationException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public interface ITableService
{
    Task<string?> ResolveAsync(string token, CancellationToken cancellationToken);
    Task<IReadOnlyList<TableListItem>> ListAsync(TableFilters filters, CancellationToken cancellationToken);
    Task<CreatedTable> CreateAsync(NewTable table, CancellationToken cancellationToken);
    Task<bool> DeactivateAsync(Guid id, CancellationToken cancellationToken);
    Task<CreatedTable?> RotateQrTokenAsync(Guid id, CancellationToken cancellationToken);
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken);
    Task<JoinedTableSession?> JoinAsync(TableSessionJoin request, CancellationToken cancellationToken);
    Task<TableSessionView?> GetSessionAsync(Guid sessionId, string participantToken, CancellationToken cancellationToken);
    Task<(TableSessionView View, Guid ItemId)> AddItemAsync(Guid sessionId, string participantToken, int expectedRevision, AddTableItem item, CancellationToken cancellationToken);
    Task<TableSessionView?> UpdateObservationAsync(Guid sessionId, string participantToken, int expectedRevision, string? observation, CancellationToken cancellationToken);
    Task<bool> DeleteItemAsync(Guid sessionId, string participantToken, int expectedRevision, Guid itemId, CancellationToken cancellationToken);
    Task<bool> LeaveAsync(Guid sessionId, string participantToken, int expectedRevision, CancellationToken cancellationToken);
    Task<TableOrderView> SubmitOrderAsync(Guid sessionId, string participantToken, CancellationToken cancellationToken);
    Task<TableOrdersView> GetTableOrdersAsync(Guid tableId, CancellationToken cancellationToken);
    Task<TableBatchResult> SendTableOrdersToKitchenAsync(Guid tableId, Guid userId, string role, CancellationToken cancellationToken);
    Task<TableBatchResult> CancelTableOrdersAsync(Guid tableId, CancellationToken cancellationToken);
    Task<TableAccountView?> GetParticipantAccountAsync(Guid sessionId, string participantToken, CancellationToken cancellationToken);
    Task<TableAccountView> RequestAccountCloseAsync(Guid sessionId, string participantToken, CancellationToken cancellationToken);
    Task<IReadOnlyList<TableAccountCloseRequestView>> GetAccountCloseRequestsAsync(CancellationToken cancellationToken);
    Task<TableAccountView> GetWaiterAccountAsync(Guid tableId, CancellationToken cancellationToken);
    Task<TableAccountView> CloseAccountAsync(Guid tableId, Guid userId, CancellationToken cancellationToken);
}
