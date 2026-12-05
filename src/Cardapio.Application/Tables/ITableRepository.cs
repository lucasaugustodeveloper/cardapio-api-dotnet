using Cardapio.Application.Persistence;
using Cardapio.Domain;

namespace Cardapio.Application.Tables;

/// <summary>
/// Persistence boundary for tables, sessions, baskets, table orders, and accounts.
/// Methods whose names describe a compound operation own its complete transaction, including all related rows.
/// </summary>
public interface ITableRepository
{
    Task<string?> ResolveAsync(string qrTokenHash, CancellationToken cancellationToken);
    Task<IReadOnlyList<TableListItem>> ListAsync(TableFilters filters, CancellationToken cancellationToken);
    Task<PersistedTable> CreateAsync(NewTable table, string qrTokenHash, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> DeactivateAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken);
    Task<PersistedTable?> RotateQrTokenAsync(Guid id, string qrTokenHash, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> DeleteAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Atomically opens/reuses the active visit and session and adds the participant.</summary>
    Task<PersistenceWrite<PersistedTableJoin>> JoinParticipantAndOpenSessionAsync(
        string qrTokenHash, string participantName, string participantTokenHash, DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<TableSessionView?> GetSessionAsync(Guid sessionId, string participantTokenHash, CancellationToken cancellationToken);

    /// <summary>Atomically checks the session revision, increments it once, and applies one basket mutation.</summary>
    Task<PersistenceWrite<TableBasketMutationResult>> MutateBasketWithRevisionAsync(
        TableBasketMutation mutation, CancellationToken cancellationToken);

    /// <summary>Atomically creates the order and snapshots, then removes the participant's basket rows.</summary>
    Task<TableOrderSubmissionWrite> SubmitBasketAsOrderAsync(
        TableOrderSubmission submission, CancellationToken cancellationToken);

    Task<TableOrdersView> GetTableOrdersAsync(Guid tableId, CancellationToken cancellationToken);

    /// <summary>Applies every eligible order transition in one transaction or rolls the entire batch back.</summary>
    Task<PersistenceWrite<TableBatchResult>> ExecuteTableOrderBatchAsync(
        Guid tableId, TableOrderBatchAction action, Guid? userId, UserRole? role, DateTimeOffset changedAt,
        CancellationToken cancellationToken);

    Task<TableAccountView?> GetParticipantAccountAsync(Guid sessionId, string participantTokenHash, CancellationToken cancellationToken);

    /// <summary>Atomically verifies empty active baskets and moves the account to CLOSE_REQUESTED.</summary>
    Task<PersistenceWrite<TableAccountView>> RequestAccountCloseAsync(
        Guid sessionId, string participantTokenHash, DateTimeOffset requestedAt, CancellationToken cancellationToken);

    Task<IReadOnlyList<TableAccountCloseRequestView>> GetAccountCloseRequestsAsync(CancellationToken cancellationToken);
    Task<TableAccountView?> GetWaiterAccountAsync(Guid tableId, CancellationToken cancellationToken);

    /// <summary>Atomically freezes the total and closes the account and all active sessions.</summary>
    Task<AccountCloseWrite> CloseAccountAsync(
        Guid tableId, Guid userId, DateTimeOffset closedAt, CancellationToken cancellationToken);
}

/// <summary>Table identity without the QR credential; the application builds the returned frontend URL.</summary>
public sealed record PersistedTable(Guid Id, string Label);

/// <summary>Join result without the participant credential; the application attaches its newly issued token.</summary>
public sealed record PersistedTableJoin(Guid SessionId, Guid ParticipantId, int Revision);

public sealed record TableBasketMutationResult(TableSessionView? Session, Guid? ItemId);

public enum TableOrderSubmissionStatus { Applied, NotFound, Conflict, UnavailableProducts, TotalOutOfRange }

public sealed record TableOrderSubmissionWrite(TableOrderSubmissionStatus Status, TableOrderView? Order = null,
    IReadOnlyList<Guid>? UnavailableProductIds = null);

public enum AccountCloseStatus { Applied, NotFound, Conflict, TotalOutOfRange }

public sealed record AccountCloseWrite(AccountCloseStatus Status, TableAccountView? Account = null);

public enum TableBasketMutationKind
{
    AddOrUpdateItem,
    UpdateParticipantObservation,
    DeleteItem,
    Leave
}

public sealed record TableBasketMutation(
    Guid SessionId,
    string ParticipantTokenHash,
    int ExpectedRevision,
    TableBasketMutationKind Kind,
    DateTimeOffset ChangedAt,
    Guid? ProductId = null,
    int? Quantity = null,
    string? Observation = null,
    Guid? ItemId = null);

public sealed record TableOrderSubmission(
    Guid SessionId,
    string ParticipantTokenHash,
    string TrackingTokenHash,
    DateTimeOffset SubmittedAt);

public enum TableOrderBatchAction
{
    SendToKitchen,
    Cancel
}

/// <summary>Provider-independent reason for an expected table persistence failure.</summary>
public enum TablePersistenceFailure
{
    NoActiveAccount,
    AccountNotAcceptingParticipants,
    NoActiveSession,
    SessionNotFound,
    ParticipantNotFound,
    AccountNotOpen,
    BasketEmpty,
    ProductUnavailable,
    StaleRevision,
    AccountAlreadyClosed,
    ActiveBasketsNotEmpty,
    TotalOutOfRange,
    ParticipantTotalOutOfRange,
    BatchConflict
}

public sealed class TablePersistenceException(TablePersistenceFailure failure) : Exception
{
    public TablePersistenceFailure Failure { get; } = failure;
}
