using Cardapio.Application.Persistence;
using Cardapio.Application.Security;
using Cardapio.Application.Time;
using Cardapio.Domain;

namespace Cardapio.Application.Tables;

public sealed class TableService(ITableRepository repository, IOpaqueTokenService tokens, IClock clock) : ITableService
{
    public Task<string?> ResolveAsync(string token, CancellationToken cancellationToken) =>
        RunAsync(() => repository.ResolveAsync(tokens.Hash(token), cancellationToken));

    public Task<IReadOnlyList<TableListItem>> ListAsync(TableFilters filters, CancellationToken cancellationToken) =>
        RunAsync(() => repository.ListAsync(filters, cancellationToken));

    public Task<CreatedTable> CreateAsync(NewTable table, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var token = tokens.Generate();
        var persisted = await repository.CreateAsync(new NewTable(table.Label.Trim()), tokens.Hash(token), clock.UtcNow,
            cancellationToken);
        return Created(persisted, token);
    });

    public Task<bool> DeactivateAsync(Guid id, CancellationToken cancellationToken) =>
        RunAsync(() => repository.DeactivateAsync(id, clock.UtcNow, cancellationToken));

    public Task<CreatedTable?> RotateQrTokenAsync(Guid id, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var token = tokens.Generate();
        var table = await repository.RotateQrTokenAsync(id, tokens.Hash(token), clock.UtcNow, cancellationToken);
        return table is null ? null : Created(table, token);
    });

    public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken) =>
        RunAsync(() => repository.DeleteAsync(id, clock.UtcNow, cancellationToken));

    public Task<JoinedTableSession?> JoinAsync(TableSessionJoin request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var participantToken = tokens.Generate();
        var result = await repository.JoinParticipantAndOpenSessionAsync(tokens.Hash(request.TableToken),
            request.Name.Trim(), tokens.Hash(participantToken), clock.UtcNow, cancellationToken);
        return result.Result switch
        {
            PersistenceWriteResult.Applied when result.Value is not null => new JoinedTableSession(
                result.Value.SessionId, result.Value.ParticipantId, participantToken, result.Value.Revision),
            PersistenceWriteResult.NotFound => null,
            PersistenceWriteResult.Conflict => throw new TableOperationException(409, "The table account is not accepting participants."),
            _ => throw new InvalidOperationException("Invalid table join result.")
        };
    });

    public Task<TableSessionView?> GetSessionAsync(Guid sessionId, string participantToken,
        CancellationToken cancellationToken) => RunAsync(() =>
        repository.GetSessionAsync(sessionId, tokens.Hash(participantToken), cancellationToken));

    public Task<(TableSessionView View, Guid ItemId)> AddItemAsync(Guid sessionId, string participantToken,
        int expectedRevision, AddTableItem item, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var result = await MutateAsync(new TableBasketMutation(sessionId, tokens.Hash(participantToken), expectedRevision,
            TableBasketMutationKind.AddOrUpdateItem, clock.UtcNow, item.ProductId, item.Quantity, item.Observation), cancellationToken);
        if (result.Result != PersistenceWriteResult.Applied || result.Value?.Session is null
            || result.Value.ItemId is not Guid itemId)
            throw new InvalidOperationException("Invalid basket add result.");
        return (result.Value.Session, itemId);
    });

    public Task<TableSessionView?> UpdateObservationAsync(Guid sessionId, string participantToken,
        int expectedRevision, string? observation, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var result = await MutateAsync(new TableBasketMutation(sessionId, tokens.Hash(participantToken), expectedRevision,
            TableBasketMutationKind.UpdateParticipantObservation, clock.UtcNow,
            Observation: string.IsNullOrEmpty(observation) ? null : observation), cancellationToken);
        return result.Value?.Session;
    });

    public Task<bool> DeleteItemAsync(Guid sessionId, string participantToken, int expectedRevision,
        Guid itemId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var result = await MutateAsync(new TableBasketMutation(sessionId, tokens.Hash(participantToken), expectedRevision,
            TableBasketMutationKind.DeleteItem, clock.UtcNow, ItemId: itemId), cancellationToken, allowMissing: true);
        return result.Result == PersistenceWriteResult.Applied;
    });

    public Task<bool> LeaveAsync(Guid sessionId, string participantToken, int expectedRevision,
        CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var result = await MutateAsync(new TableBasketMutation(sessionId, tokens.Hash(participantToken), expectedRevision,
            TableBasketMutationKind.Leave, clock.UtcNow), cancellationToken);
        return result.Result == PersistenceWriteResult.Applied;
    });

    public Task<TableOrderView> SubmitOrderAsync(Guid sessionId, string participantToken,
        CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var trackingToken = tokens.Generate();
        var result = await repository.SubmitBasketAsOrderAsync(new TableOrderSubmission(sessionId,
            tokens.Hash(participantToken), tokens.Hash(trackingToken), clock.UtcNow), cancellationToken);
        return result.Status switch
        {
            TableOrderSubmissionStatus.Applied when result.Order is not null => result.Order with { TrackingToken = trackingToken },
            TableOrderSubmissionStatus.NotFound => throw new TableOperationException(404, "Participant or session not found."),
            TableOrderSubmissionStatus.Conflict => throw new TableOperationException(409, "The table account is not open."),
            TableOrderSubmissionStatus.UnavailableProducts => throw new TableOperationException(409, "A basket product is no longer available."),
            TableOrderSubmissionStatus.TotalOutOfRange => throw new TableOperationException(422, "Order total is outside the supported range."),
            _ => throw new InvalidOperationException("Invalid table order submission result.")
        };
    });

    public Task<TableOrdersView> GetTableOrdersAsync(Guid tableId, CancellationToken cancellationToken) =>
        RunAsync(() => repository.GetTableOrdersAsync(tableId, cancellationToken));

    public Task<TableBatchResult> SendTableOrdersToKitchenAsync(Guid tableId, Guid userId, string role,
        CancellationToken cancellationToken) => RunAsync(() => BatchAsync(tableId, TableOrderBatchAction.SendToKitchen,
            userId, ParseRole(role), cancellationToken));

    public Task<TableBatchResult> CancelTableOrdersAsync(Guid tableId, CancellationToken cancellationToken) =>
        RunAsync(() => BatchAsync(tableId, TableOrderBatchAction.Cancel, null, null, cancellationToken));

    public Task<TableAccountView?> GetParticipantAccountAsync(Guid sessionId, string participantToken,
        CancellationToken cancellationToken) => RunAsync(() =>
        repository.GetParticipantAccountAsync(sessionId, tokens.Hash(participantToken), cancellationToken));

    public Task<TableAccountView> RequestAccountCloseAsync(Guid sessionId, string participantToken,
        CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var result = await repository.RequestAccountCloseAsync(sessionId, tokens.Hash(participantToken), clock.UtcNow,
            cancellationToken);
        return result.Result switch
        {
            PersistenceWriteResult.Applied when result.Value is not null => result.Value,
            PersistenceWriteResult.NotFound => throw new TableOperationException(404, "Participant or session not found."),
            PersistenceWriteResult.Conflict => throw new TableOperationException(409, "The table account is already closed."),
            _ => throw new InvalidOperationException("Invalid account close request result.")
        };
    });

    public Task<IReadOnlyList<TableAccountCloseRequestView>> GetAccountCloseRequestsAsync(CancellationToken cancellationToken) =>
        RunAsync(() => repository.GetAccountCloseRequestsAsync(cancellationToken));

    public Task<TableAccountView> GetWaiterAccountAsync(Guid tableId, CancellationToken cancellationToken) => RunAsync(async () =>
        await repository.GetWaiterAccountAsync(tableId, cancellationToken)
        ?? throw new TableOperationException(404, "No active table account was found."));

    public Task<TableAccountView> CloseAccountAsync(Guid tableId, Guid userId, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            var result = await repository.CloseAccountAsync(tableId, userId, clock.UtcNow, cancellationToken);
            return result.Status switch
            {
                AccountCloseStatus.Applied when result.Account is not null => result.Account,
                AccountCloseStatus.NotFound => throw new TableOperationException(404, "No active table account was found."),
                AccountCloseStatus.Conflict => throw new TableOperationException(409, "The table account has no close request."),
                AccountCloseStatus.TotalOutOfRange => throw new TableOperationException(422, "Account total is outside the supported JSON range."),
                _ => throw new InvalidOperationException("Invalid account close result.")
            };
        });

    private async Task<PersistenceWrite<TableBasketMutationResult>> MutateAsync(TableBasketMutation mutation,
        CancellationToken cancellationToken, bool allowMissing = false)
    {
        var result = await repository.MutateBasketWithRevisionAsync(mutation, cancellationToken);
        if (result.Result == PersistenceWriteResult.Conflict)
            throw new TableOperationException(409, "Session revision is stale.");
        if (result.Result == PersistenceWriteResult.NotFound && !allowMissing)
            throw new TableOperationException(404, "Participant or session not found.");
        return result;
    }

    private async Task<TableBatchResult> BatchAsync(Guid tableId, TableOrderBatchAction action, Guid? userId,
        UserRole? role, CancellationToken cancellationToken)
    {
        var result = await repository.ExecuteTableOrderBatchAsync(tableId, action, userId, role, clock.UtcNow,
            cancellationToken);
        return result.Result switch
        {
            PersistenceWriteResult.Applied when result.Value is not null => result.Value,
            PersistenceWriteResult.NotFound => throw new TableOperationException(404, "No active table account was found."),
            PersistenceWriteResult.Conflict => throw new TableOperationException(409, "A table order changed during the batch operation."),
            _ => throw new InvalidOperationException("Invalid table batch result.")
        };
    }

    private static UserRole ParseRole(string role) => role switch
    {
        "OWNER" => UserRole.Owner,
        "MANAGER" => UserRole.Manager,
        _ => UserRole.Waiter
    };

    private static CreatedTable Created(PersistedTable table, string token) =>
        new(table.Id, table.Label, "/mesa/" + token);

    private static async Task<T> RunAsync<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch (TablePersistenceException error) { throw ToOperationException(error.Failure); }
    }

    private static TableOperationException ToOperationException(TablePersistenceFailure failure) => failure switch
    {
        TablePersistenceFailure.NoActiveAccount => new(404, "No active table account was found."),
        TablePersistenceFailure.AccountNotAcceptingParticipants => new(409, "The table account is not accepting participants."),
        TablePersistenceFailure.NoActiveSession => new(409, "The table has no active order session."),
        TablePersistenceFailure.SessionNotFound => new(404, "Session not found."),
        TablePersistenceFailure.ParticipantNotFound => new(404, "Participant or session not found."),
        TablePersistenceFailure.AccountNotOpen => new(409, "The table account is not open."),
        TablePersistenceFailure.BasketEmpty => new(409, "The participant basket is empty."),
        TablePersistenceFailure.ProductUnavailable => new(409, "Product is unavailable."),
        TablePersistenceFailure.StaleRevision => new(409, "Session revision is stale."),
        TablePersistenceFailure.AccountAlreadyClosed => new(409, "The table account is already closed."),
        TablePersistenceFailure.ActiveBasketsNotEmpty => new(409, "Active participant baskets must be empty."),
        TablePersistenceFailure.TotalOutOfRange => new(422, "Account total is outside the supported JSON range."),
        TablePersistenceFailure.ParticipantTotalOutOfRange => new(422, "Participant total is outside the supported JSON range."),
        TablePersistenceFailure.BatchConflict => new(409, "A table order changed during the batch operation."),
        _ => throw new ArgumentOutOfRangeException(nameof(failure))
    };
}
