using System.Data;
using System.Security.Cryptography;
using Cardapio.Application.Orders;
using Cardapio.Application.Tables;
using Cardapio.Application.Persistence;
using Cardapio.Domain;
using Cardapio.Infrastructure.PostgreSql.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Cardapio.Infrastructure.PostgreSql.Tables;

public sealed class PostgreSqlTableRepository(PostgreSqlDbContext database) : ITableRepository
{
    public async Task<string?> ResolveAsync(string qrTokenHash, CancellationToken cancellationToken)
    {
        return await database.DiningTables.AsNoTracking()
            .Where(table => table.QrTokenHash == qrTokenHash && table.IsActive && table.DeletedAt == null)
            .Select(table => table.Label).SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TableListItem>> ListAsync(TableFilters filters, CancellationToken cancellationToken)
    {
        var query = database.DiningTables.AsNoTracking().Where(table => table.DeletedAt == null);
        if (filters.Active is not null) query = query.Where(table => table.IsActive == filters.Active);
        var rows = await query.Select(table => new
        {
            table.Id,
            table.Label,
            table.IsActive,
            table.CreatedAt,
            table.UpdatedAt,
            LastClosedAt = table.Accounts.Where(account => account.Status == TableAccountStatus.Closed)
                .Max(account => (DateTimeOffset?)account.ClosedAt)
        }).ToListAsync(cancellationToken);
        return rows.Where(row => (filters.From is null || row.LastClosedAt >= filters.From)
                && (filters.To is null || row.LastClosedAt < filters.To))
            .Select(row => new TableListItem(row.Id, row.Label, row.IsActive, row.CreatedAt, row.UpdatedAt, row.LastClosedAt))
            .OrderBy(row => row.Label, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<PersistedTable> CreateAsync(NewTable request, string qrTokenHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var table = new DiningTable
        {
            Label = request.Label,
            QrTokenHash = qrTokenHash,
            CreatedAt = now
        };
        database.DiningTables.Add(table);
        await database.SaveChangesAsync(cancellationToken);
        return Persisted(table);
    }

    public async Task<bool> DeactivateAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var table = await database.DiningTables.SingleOrDefaultAsync(row => row.Id == id && row.DeletedAt == null, cancellationToken);
        if (table is null) return false;
        table.IsActive = false;
        table.UpdatedAt = now;
        await database.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<PersistedTable?> RotateQrTokenAsync(Guid id, string qrTokenHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var table = await database.DiningTables.SingleOrDefaultAsync(row => row.Id == id && row.DeletedAt == null, cancellationToken);
        if (table is null) return null;
        table.QrTokenHash = qrTokenHash;
        table.UpdatedAt = now;
        await database.SaveChangesAsync(cancellationToken);
        return Persisted(table);
    }

    public async Task<bool> DeleteAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var table = await database.DiningTables.SingleOrDefaultAsync(row => row.Id == id && row.DeletedAt == null, cancellationToken);
        if (table is null) return false;
        table.IsActive = false;
        table.DeletedAt = now;
        table.UpdatedAt = now;
        table.QrTokenHash = Convert.ToHexString(SHA256.HashData(RandomNumberGenerator.GetBytes(32)));
        await database.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<PersistenceWrite<PersistedTableJoin>> JoinParticipantAndOpenSessionAsync(
        string qrTokenHash, string participantName, string participantTokenHash, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var table = await database.DiningTables.FromSqlInterpolated($"SELECT * FROM \"DiningTables\" WHERE \"QrTokenHash\" = {qrTokenHash} AND \"IsActive\" = TRUE AND \"DeletedAt\" IS NULL FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (table is null) return new PersistenceWrite<PersistedTableJoin>(PersistenceWriteResult.NotFound);

        var account = await database.TableAccounts.SingleOrDefaultAsync(row => row.DiningTableId == table.Id
            && row.Status != TableAccountStatus.Closed, cancellationToken);
        TableOrderSession session;
        if (account is null)
        {
            account = new TableAccount { DiningTableId = table.Id, Status = TableAccountStatus.Open, OpenedAt = now };
            session = new TableOrderSession { DiningTableId = table.Id, TableAccount = account, CreatedAt = now, IsActive = true };
            database.TableAccounts.Add(account);
            database.TableOrderSessions.Add(session);
        }
        else
        {
            if (account.Status != TableAccountStatus.Open) throw new TablePersistenceException(TablePersistenceFailure.AccountNotAcceptingParticipants);
            session = await database.TableOrderSessions.SingleOrDefaultAsync(row => row.TableAccountId == account.Id && row.IsActive, cancellationToken)
                ?? throw new TablePersistenceException(TablePersistenceFailure.NoActiveSession);
        }

        var participant = new TableOrderParticipant
        {
            Session = session,
            Name = participantName,
            TokenHash = participantTokenHash,
            JoinedAt = now,
            IsActive = true
        };
        database.TableOrderParticipants.Add(participant);
        session.Revision++;
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new PersistenceWrite<PersistedTableJoin>(PersistenceWriteResult.Applied,
            new PersistedTableJoin(session.Id, participant.Id, session.Revision));
    }

    public async Task<TableSessionView?> GetSessionAsync(Guid sessionId, string participantTokenHash, CancellationToken cancellationToken)
    {
        var participant = await FindParticipantAsync(sessionId, participantTokenHash, cancellationToken);
        if (participant is null) return null;
        return await BuildSessionViewAsync(sessionId, cancellationToken);
    }

    public async Task<TableOrderSubmissionWrite> SubmitBasketAsOrderAsync(TableOrderSubmission submission,
        CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var session = await database.TableOrderSessions
            .FromSqlInterpolated($"SELECT * FROM \"TableOrderSessions\" WHERE \"Id\" = {submission.SessionId} AND \"IsActive\" = TRUE FOR UPDATE")
            .Include(row => row.TableAccount).SingleOrDefaultAsync(cancellationToken)
            ?? throw new TablePersistenceException(TablePersistenceFailure.SessionNotFound);
        var participant = await FindParticipantAsync(submission.SessionId, submission.ParticipantTokenHash, cancellationToken)
            ?? throw new TablePersistenceException(TablePersistenceFailure.ParticipantNotFound);
        await database.TableAccounts
            .FromSqlInterpolated($"SELECT * FROM \"TableAccounts\" WHERE \"Id\" = {session.TableAccountId} FOR UPDATE")
            .SingleAsync(cancellationToken);
        if (session.TableAccount.Status != TableAccountStatus.Open)
            throw new TablePersistenceException(TablePersistenceFailure.AccountNotOpen);

        var productIds = await database.TableOrderItems.Where(row => row.ParticipantId == participant.Id)
            .Select(row => row.ProductId).Distinct().ToArrayAsync(cancellationToken);
        await database.Products.FromSqlInterpolated($"SELECT * FROM \"Products\" WHERE \"Id\" = ANY({productIds}) FOR SHARE")
            .AsNoTracking().ToArrayAsync(cancellationToken);
        var basket = await database.TableOrderItems.Include(row => row.Product)
            .Where(row => row.ParticipantId == participant.Id).OrderBy(row => row.Id).ToArrayAsync(cancellationToken);
        if (basket.Length == 0) throw new TablePersistenceException(TablePersistenceFailure.BasketEmpty);
        if (basket.Any(row => !row.Product.Available || row.Product.DeletedAt is not null))
            return new TableOrderSubmissionWrite(TableOrderSubmissionStatus.UnavailableProducts);
        var prices = basket.Select(row => PriceCents.TryCreate(row.Product.PriceCents, out var price)
            ? new OrderLinePriceInput(price, row.Quantity)
            : default).ToArray();
        if (!OrderPricing.TryCalculate(prices, out var totals))
            return new TableOrderSubmissionWrite(TableOrderSubmissionStatus.TotalOutOfRange);

        var order = new Order
        {
            CustomerName = participant.Name,
            DiningTableId = session.DiningTableId,
            TableAccountId = session.TableAccountId,
            SessionId = session.Id,
            ParticipantId = participant.Id,
            Status = OrderStatus.PendingWaitress,
            SubtotalCents = totals.SubtotalCents,
            TotalCents = totals.TotalCents,
            TrackingTokenHash = submission.TrackingTokenHash,
            CreatedAt = submission.SubmittedAt
        };
        for (var index = 0; index < basket.Length; index++)
        {
            var source = basket[index];
            var priced = totals.Items[index];
            order.Items.Add(new OrderItem
            {
                ProductId = source.ProductId,
                ParticipantId = participant.Id,
                ProductNameSnapshot = source.Product.Name,
                UnitPriceCents = priced.UnitPriceCents,
                Quantity = priced.Quantity,
                LineTotalCents = priced.LineTotalCents,
                ParticipantNameSnapshot = participant.Name,
                Observation = source.Observation
            });
        }

        database.Orders.Add(order);
        database.TableOrderItems.RemoveRange(basket);
        session.Revision++;
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new TableOrderSubmissionWrite(TableOrderSubmissionStatus.Applied, ToTableOrderView(order));
    }

    public async Task<TableOrdersView> GetTableOrdersAsync(Guid tableId, CancellationToken cancellationToken)
    {
        var accountId = await database.TableAccounts.AsNoTracking()
            .Where(row => row.DiningTableId == tableId && row.Status != TableAccountStatus.Closed)
            .Select(row => (Guid?)row.Id).SingleOrDefaultAsync(cancellationToken);
        if (accountId is null) throw new TablePersistenceException(TablePersistenceFailure.NoActiveAccount);
        var orders = await database.Orders.AsNoTracking().Include(row => row.Items)
            .Where(row => row.TableAccountId == accountId && row.Status != OrderStatus.Cancelled)
            .OrderBy(row => row.CreatedAt).ThenBy(row => row.Id).ToArrayAsync(cancellationToken);
        var views = orders.Select(order => ToTableOrderView(order)).ToArray();
        return new TableOrdersView(views, views.Sum(order => (long)order.TotalCents));
    }

    public async Task<PersistenceWrite<TableBatchResult>> ExecuteTableOrderBatchAsync(
        Guid tableId, TableOrderBatchAction action, Guid? userId, UserRole? role, DateTimeOffset changedAt,
        CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var account = await LockActiveAccountAsync(tableId, cancellationToken);
        var orders = await database.Orders.Where(row => row.TableAccountId == account.Id
                && (row.Status == OrderStatus.PendingWaitress
                    || (action == TableOrderBatchAction.Cancel && row.Status == OrderStatus.SentToKitchen)))
            .OrderBy(row => row.Id).ToArrayAsync(cancellationToken);
        foreach (var order in orders)
        {
            var query = database.Orders.Where(row => row.Id == order.Id && row.Status == order.Status);
            var updated = action switch
            {
                TableOrderBatchAction.SendToKitchen when userId.HasValue && role.HasValue =>
                    await query.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Status, OrderStatus.SentToKitchen)
                        .SetProperty(row => row.ApprovedByUserId, userId.Value)
                        .SetProperty(row => row.ApprovedByRole, role.Value)
                        .SetProperty(row => row.ApprovedAt, changedAt), cancellationToken),
                TableOrderBatchAction.Cancel =>
                    await query.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Status, OrderStatus.Cancelled)
                        .SetProperty(row => row.CancelledAt, changedAt), cancellationToken),
                _ => throw new ArgumentException("Invalid batch actor or action.", nameof(action))
            };
            if (updated != 1) throw new TablePersistenceException(TablePersistenceFailure.BatchConflict);
        }
        await transaction.CommitAsync(cancellationToken);
        return new PersistenceWrite<TableBatchResult>(PersistenceWriteResult.Applied, new TableBatchResult(orders.Length));
    }

    public async Task<TableAccountView?> GetParticipantAccountAsync(Guid sessionId, string participantTokenHash, CancellationToken cancellationToken)
    {
        if (await FindParticipantAsync(sessionId, participantTokenHash, cancellationToken) is null) return null;
        var session = await database.TableOrderSessions.AsNoTracking().SingleOrDefaultAsync(row => row.Id == sessionId, cancellationToken)
            ?? throw new TablePersistenceException(TablePersistenceFailure.SessionNotFound);
        var account = await database.TableAccounts.AsNoTracking().SingleAsync(row => row.Id == session.TableAccountId, cancellationToken);
        return await BuildAccountViewAsync(account.Id, false, cancellationToken);
    }

    public async Task<PersistenceWrite<TableAccountView>> RequestAccountCloseAsync(
        Guid sessionId, string participantTokenHash, DateTimeOffset requestedAt, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var session = await database.TableOrderSessions
            .FromSqlInterpolated($"SELECT * FROM \"TableOrderSessions\" WHERE \"Id\" = {sessionId} FOR UPDATE")
            .Include(row => row.TableAccount).SingleOrDefaultAsync(cancellationToken)
            ?? throw new TablePersistenceException(TablePersistenceFailure.SessionNotFound);
        if (await FindParticipantAsync(sessionId, participantTokenHash, cancellationToken) is null)
            throw new TablePersistenceException(TablePersistenceFailure.ParticipantNotFound);
        var account = session.TableAccount;
        if (account.Status == TableAccountStatus.Closed) throw new TablePersistenceException(TablePersistenceFailure.AccountAlreadyClosed);
        var hasBasketItems = await database.TableOrderItems.AnyAsync(item => item.Participant.SessionId == sessionId
            && item.Participant.IsActive, cancellationToken);
        if (hasBasketItems) throw new TablePersistenceException(TablePersistenceFailure.ActiveBasketsNotEmpty);
        if (account.Status == TableAccountStatus.Open)
        {
            account.Status = TableAccountStatus.CloseRequested;
            account.CloseRequestedAt = requestedAt;
            await database.SaveChangesAsync(cancellationToken);
        }
        var result = await BuildAccountViewAsync(account.Id, false, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new PersistenceWrite<TableAccountView>(PersistenceWriteResult.Applied, result);
    }

    public async Task<IReadOnlyList<TableAccountCloseRequestView>> GetAccountCloseRequestsAsync(CancellationToken cancellationToken)
    {
        var ids = await database.TableAccounts.AsNoTracking().Where(row => row.Status == TableAccountStatus.CloseRequested)
            .OrderBy(row => row.CloseRequestedAt).Select(row => row.Id).ToArrayAsync(cancellationToken);
        var result = new List<TableAccountCloseRequestView>(ids.Length);
        foreach (var id in ids)
        {
            var account = await database.TableAccounts.AsNoTracking().Include(row => row.DiningTable).SingleAsync(row => row.Id == id, cancellationToken);
            var view = await BuildAccountViewAsync(id, false, cancellationToken);
            result.Add(new TableAccountCloseRequestView(account.DiningTableId, id, account.DiningTable.Label, account.CloseRequestedAt!.Value, view.TotalCents));
        }
        return result;
    }

    public async Task<TableAccountView?> GetWaiterAccountAsync(Guid tableId, CancellationToken cancellationToken)
    {
        var account = await database.TableAccounts.AsNoTracking().Where(row => row.DiningTableId == tableId && row.Status != TableAccountStatus.Closed)
            .Select(row => (Guid?)row.Id).SingleOrDefaultAsync(cancellationToken);
        return account is null ? null : await BuildAccountViewAsync(account.Value, true, cancellationToken);
    }

    public async Task<AccountCloseWrite> CloseAccountAsync(Guid tableId, Guid userId,
        DateTimeOffset closedAt, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await database.TableOrderSessions
            .FromSqlInterpolated($"SELECT * FROM \"TableOrderSessions\" WHERE \"DiningTableId\" = {tableId} AND \"IsActive\" = TRUE FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        var account = await database.TableAccounts
            .FromSqlInterpolated($"SELECT * FROM \"TableAccounts\" WHERE \"DiningTableId\" = {tableId} AND \"Status\" IN ('OPEN', 'CLOSE_REQUESTED') FOR UPDATE")
            .Include(row => row.Sessions).SingleOrDefaultAsync(cancellationToken)
            ?? throw new TablePersistenceException(TablePersistenceFailure.NoActiveAccount);
        if (account.Status != TableAccountStatus.CloseRequested) return new AccountCloseWrite(AccountCloseStatus.Conflict);
        var total = await database.Orders.Where(row => row.TableAccountId == account.Id && row.Status != OrderStatus.Cancelled)
            .SumAsync(row => (long?)row.TotalCents, cancellationToken) ?? 0L;
        if (!AccountTotalJsonNumber.TryCreate(total, out _))
            return new AccountCloseWrite(AccountCloseStatus.TotalOutOfRange);
        account.Status = TableAccountStatus.Closed;
        account.FinalTotalCents = total;
        account.ClosedAt = closedAt;
        account.ClosedByUserId = userId;
        foreach (var session in account.Sessions.Where(row => row.IsActive))
        {
            session.IsActive = false;
            session.EndedAt = account.ClosedAt;
        }
        await database.SaveChangesAsync(cancellationToken);
        var result = await BuildAccountViewAsync(account.Id, true, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new AccountCloseWrite(AccountCloseStatus.Applied, result);
    }

    private async Task<TableAccountView> BuildAccountViewAsync(Guid accountId, bool includePeople, CancellationToken cancellationToken)
    {
        var account = await database.TableAccounts.AsNoTracking().SingleAsync(row => row.Id == accountId, cancellationToken);
        var total = account.Status == TableAccountStatus.Closed && account.FinalTotalCents.HasValue
            ? account.FinalTotalCents.Value
            : await database.Orders.Where(row => row.TableAccountId == accountId && row.Status != OrderStatus.Cancelled)
                .SumAsync(row => (long?)row.TotalCents, cancellationToken) ?? 0L;
        if (!AccountTotalJsonNumber.TryCreate(total, out _))
            throw new TablePersistenceException(TablePersistenceFailure.TotalOutOfRange);
        var visibleOrders = await database.Orders.AsNoTracking().Include(row => row.Items)
            .Where(row => row.TableAccountId == accountId
                && row.Status != OrderStatus.Cancelled && row.ApprovedByRole == UserRole.Waiter)
            .OrderBy(row => row.CreatedAt).ThenBy(row => row.Id).ToArrayAsync(cancellationToken);
        var orders = visibleOrders.Select(order => ToTableOrderView(order)).ToArray();
        IReadOnlyList<TablePersonTotal>? people = null;
        if (includePeople)
        {
            var participantOrders = await database.Orders.AsNoTracking().Where(row => row.TableAccountId == accountId
                    && row.Status != OrderStatus.Cancelled && row.ParticipantId != null)
                .Select(row => new { ParticipantId = row.ParticipantId!.Value, Name = row.CustomerName ?? string.Empty, row.TotalCents })
                .ToArrayAsync(cancellationToken);
            people = participantOrders.GroupBy(row => new { row.ParticipantId, row.Name })
                .Select(group => new TablePersonTotal(group.Key.ParticipantId, group.Key.Name, group.Sum(row => (long)row.TotalCents)))
                .OrderBy(row => row.ParticipantName).ThenBy(row => row.ParticipantId).ToArray();
            if (people.Any(person => !AccountTotalJsonNumber.TryCreate(person.TotalCents, out _)))
                throw new TablePersistenceException(TablePersistenceFailure.ParticipantTotalOutOfRange);
        }
        return new TableAccountView(accountId, AccountStatusName(account.Status), total, orders, people);
    }

    public async Task<PersistenceWrite<TableBasketMutationResult>> MutateBasketWithRevisionAsync(
        TableBasketMutation mutation, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var participant = await GetWritableParticipantAsync(mutation.SessionId, mutation.ParticipantTokenHash,
            mutation.ExpectedRevision, cancellationToken);
        Guid? itemId = null;
        if (mutation.Kind == TableBasketMutationKind.AddOrUpdateItem)
        {
            var product = await database.Products.SingleOrDefaultAsync(row => row.Id == mutation.ProductId
                && row.Available && row.DeletedAt == null, cancellationToken)
                ?? throw new TablePersistenceException(TablePersistenceFailure.ProductUnavailable);
            var basketItem = await database.TableOrderItems.SingleOrDefaultAsync(row => row.ParticipantId == participant.Id
                && row.ProductId == product.Id, cancellationToken);
            if (basketItem is null)
            {
                basketItem = new TableOrderItem
                {
                    ParticipantId = participant.Id,
                    ProductId = product.Id,
                    Quantity = mutation.Quantity!.Value,
                    Observation = mutation.Observation,
                    UpdatedAt = mutation.ChangedAt
                };
                database.TableOrderItems.Add(basketItem);
            }
            else
            {
                basketItem.Quantity = mutation.Quantity!.Value;
                basketItem.Observation = mutation.Observation;
                basketItem.UpdatedAt = mutation.ChangedAt;
            }
            await database.SaveChangesAsync(cancellationToken);
            itemId = basketItem.Id;
        }
        else if (mutation.Kind == TableBasketMutationKind.UpdateParticipantObservation)
        {
            participant.Observation = mutation.Observation;
            await database.SaveChangesAsync(cancellationToken);
        }
        else if (mutation.Kind == TableBasketMutationKind.DeleteItem)
        {
            var item = await database.TableOrderItems.SingleOrDefaultAsync(row => row.Id == mutation.ItemId
                && row.ParticipantId == participant.Id, cancellationToken);
            if (item is null) return new PersistenceWrite<TableBasketMutationResult>(PersistenceWriteResult.NotFound);
            database.TableOrderItems.Remove(item);
            await database.SaveChangesAsync(cancellationToken);
        }
        else if (mutation.Kind == TableBasketMutationKind.Leave)
        {
            var items = await database.TableOrderItems.Where(row => row.ParticipantId == participant.Id)
                .ToArrayAsync(cancellationToken);
            database.TableOrderItems.RemoveRange(items);
            participant.IsActive = false;
            participant.LeftAt = mutation.ChangedAt;
            await database.SaveChangesAsync(cancellationToken);
        }
        else throw new ArgumentOutOfRangeException(nameof(mutation));
        await transaction.CommitAsync(cancellationToken);
        var sessionView = mutation.Kind is TableBasketMutationKind.AddOrUpdateItem
            or TableBasketMutationKind.UpdateParticipantObservation
            ? await BuildSessionViewAsync(mutation.SessionId, cancellationToken) : null;
        return new PersistenceWrite<TableBasketMutationResult>(PersistenceWriteResult.Applied,
            new TableBasketMutationResult(sessionView, itemId));
    }

    private async Task<TableOrderParticipant> GetWritableParticipantAsync(
        Guid sessionId, string participantTokenHash, int expectedRevision, CancellationToken cancellationToken)
    {
        var updated = await database.TableOrderSessions.Where(row => row.Id == sessionId && row.IsActive && row.Revision == expectedRevision)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Revision, expectedRevision + 1), cancellationToken);
        if (updated != 1)
        {
            var exists = await database.TableOrderSessions.AnyAsync(row => row.Id == sessionId && row.IsActive, cancellationToken);
            throw new TablePersistenceException(exists
                ? TablePersistenceFailure.StaleRevision : TablePersistenceFailure.SessionNotFound);
        }
        var participant = await FindParticipantAsync(sessionId, participantTokenHash, cancellationToken)
            ?? throw new TablePersistenceException(TablePersistenceFailure.ParticipantNotFound);
        var session = await database.TableOrderSessions.Include(row => row.TableAccount)
            .SingleOrDefaultAsync(row => row.Id == sessionId && row.IsActive, cancellationToken)
            ?? throw new TablePersistenceException(TablePersistenceFailure.SessionNotFound);
        if (session.TableAccount.Status != TableAccountStatus.Open)
            throw new TablePersistenceException(TablePersistenceFailure.AccountNotOpen);
        return participant;
    }

    private async Task<TableOrderParticipant?> FindParticipantAsync(Guid sessionId, string participantTokenHash, CancellationToken cancellationToken)
    {
        return await database.TableOrderParticipants.SingleOrDefaultAsync(row => row.SessionId == sessionId
            && row.TokenHash == participantTokenHash && row.IsActive, cancellationToken);
    }

    private async Task<TableSessionView> BuildSessionViewAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        var session = await database.TableOrderSessions.AsNoTracking().SingleAsync(row => row.Id == sessionId, cancellationToken);
        var participants = await database.TableOrderParticipants.AsNoTracking().Where(row => row.SessionId == sessionId && row.IsActive)
            .Select(row => new
            {
                row.Id,
                row.Name,
                row.Observation,
                Basket = row.BasketItems.Select(item => new TableBasketItem(item.Id, item.ProductId, item.Product.Name,
                    item.Quantity, item.Observation, (long)item.Quantity * item.Product.PriceCents)).ToArray()
            }).ToListAsync(cancellationToken);
        var views = participants.Select(row => new TableParticipantView(row.Id, row.Name, row.Observation, row.Basket)).ToArray();
        var orders = await database.Orders.AsNoTracking().Include(row => row.Items)
            .Where(row => row.SessionId == sessionId).OrderBy(row => row.CreatedAt).ThenBy(row => row.Id)
            .ToArrayAsync(cancellationToken);
        return new TableSessionView(session.Id, session.DiningTableId, session.TableAccountId, session.Revision,
            views, orders.Select(order => ToTableOrderView(order)).ToArray(),
            views.SelectMany(row => row.Basket).Sum(item => item.LineTotalCents));
    }

    private async Task<TableAccount> LockActiveAccountAsync(Guid tableId, CancellationToken cancellationToken) =>
        await database.TableAccounts
            .FromSqlInterpolated($"SELECT * FROM \"TableAccounts\" WHERE \"DiningTableId\" = {tableId} AND \"Status\" IN ('OPEN', 'CLOSE_REQUESTED') FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
        ?? throw new TablePersistenceException(TablePersistenceFailure.NoActiveAccount);

    private static TableOrderView ToTableOrderView(Order order, string? trackingToken = null) => new(order.Id,
        order.CustomerName, StatusName(order.Status), order.SubtotalCents, order.TotalCents, order.CreatedAt,
        order.Items.Select(item => new TableOrderItemView(item.ParticipantId, item.ParticipantNameSnapshot,
            item.ProductNameSnapshot, item.UnitPriceCents, item.Quantity, item.Observation, item.LineTotalCents)).ToArray(),
        trackingToken, order.ApprovedByUserId, order.ApprovedByRole?.ToString().ToUpperInvariant(), order.ApprovedAt,
        order.PreparingAt, order.ReadyAt, order.DeliveredAt, order.CancelledAt);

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

    private static string AccountStatusName(TableAccountStatus status) => status switch
    {
        TableAccountStatus.Open => "OPEN",
        TableAccountStatus.CloseRequested => "CLOSE_REQUESTED",
        TableAccountStatus.Closed => "CLOSED",
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };

    private static PersistedTable Persisted(DiningTable table) => new(table.Id, table.Label);
}
