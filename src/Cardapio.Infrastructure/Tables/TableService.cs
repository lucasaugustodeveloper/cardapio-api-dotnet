using System.Data;
using Cardapio.Application.Security;
using Cardapio.Application.Orders;
using Cardapio.Application.Tables;
using Cardapio.Application.Time;
using Cardapio.Domain;
using Cardapio.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Cardapio.Infrastructure.Tables;

public sealed class TableService(CardapioDbContext database, IOpaqueTokenService tokens, IClock clock) : ITableService
{
    public async Task<string?> ResolveAsync(string token, CancellationToken cancellationToken)
    {
        var hash = tokens.Hash(token);
        return await database.DiningTables.AsNoTracking()
            .Where(table => table.QrTokenHash == hash && table.IsActive && table.DeletedAt == null)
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

    public async Task<CreatedTable> CreateAsync(NewTable request, CancellationToken cancellationToken)
    {
        var token = tokens.Generate();
        var table = new DiningTable
        {
            Label = request.Label.Trim(),
            QrTokenHash = tokens.Hash(token),
            CreatedAt = clock.UtcNow
        };
        database.DiningTables.Add(table);
        await database.SaveChangesAsync(cancellationToken);
        return Created(table, token);
    }

    public async Task<bool> DeactivateAsync(Guid id, CancellationToken cancellationToken)
    {
        var table = await database.DiningTables.SingleOrDefaultAsync(row => row.Id == id && row.DeletedAt == null, cancellationToken);
        if (table is null) return false;
        table.IsActive = false;
        table.UpdatedAt = clock.UtcNow;
        await database.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<CreatedTable?> RotateQrTokenAsync(Guid id, CancellationToken cancellationToken)
    {
        var table = await database.DiningTables.SingleOrDefaultAsync(row => row.Id == id && row.DeletedAt == null, cancellationToken);
        if (table is null) return null;
        var token = tokens.Generate();
        table.QrTokenHash = tokens.Hash(token);
        table.UpdatedAt = clock.UtcNow;
        await database.SaveChangesAsync(cancellationToken);
        return Created(table, token);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var table = await database.DiningTables.SingleOrDefaultAsync(row => row.Id == id && row.DeletedAt == null, cancellationToken);
        if (table is null) return false;
        table.IsActive = false;
        table.DeletedAt = clock.UtcNow;
        table.UpdatedAt = clock.UtcNow;
        table.QrTokenHash = tokens.Hash(tokens.Generate());
        await database.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<JoinedTableSession?> JoinAsync(TableSessionJoin request, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var tableHash = tokens.Hash(request.TableToken);
        var table = await database.DiningTables.FromSqlInterpolated($"SELECT * FROM [DiningTables] WITH (UPDLOCK, HOLDLOCK) WHERE [QrTokenHash] = {tableHash} AND [IsActive] = 1 AND [DeletedAt] IS NULL")
            .SingleOrDefaultAsync(cancellationToken);
        if (table is null) return null;

        var now = clock.UtcNow;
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
            if (account.Status != TableAccountStatus.Open) throw new TableOperationException(409, "The table account is not accepting participants.");
            session = await database.TableOrderSessions.SingleOrDefaultAsync(row => row.TableAccountId == account.Id && row.IsActive, cancellationToken)
                ?? throw new TableOperationException(409, "The table has no active order session.");
        }

        var participantToken = tokens.Generate();
        var participant = new TableOrderParticipant
        {
            Session = session,
            Name = request.Name.Trim(),
            TokenHash = tokens.Hash(participantToken),
            JoinedAt = now,
            IsActive = true
        };
        database.TableOrderParticipants.Add(participant);
        session.Revision++;
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new JoinedTableSession(session.Id, participant.Id, participantToken, session.Revision);
    }

    public async Task<TableSessionView?> GetSessionAsync(Guid sessionId, string participantToken, CancellationToken cancellationToken)
    {
        var participant = await FindParticipantAsync(sessionId, participantToken, cancellationToken);
        if (participant is null) return null;
        return await BuildSessionViewAsync(sessionId, cancellationToken);
    }

    public async Task<TableOrderView> SubmitOrderAsync(Guid sessionId, string participantToken, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var session = await database.TableOrderSessions
            .FromSqlInterpolated($"SELECT * FROM [TableOrderSessions] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {sessionId} AND [IsActive] = 1")
            .Include(row => row.TableAccount).SingleOrDefaultAsync(cancellationToken)
            ?? throw new TableOperationException(404, "Session not found.");
        var participant = await FindParticipantAsync(sessionId, participantToken, cancellationToken)
            ?? throw new TableOperationException(404, "Participant or session not found.");
        await database.TableAccounts
            .FromSqlInterpolated($"SELECT * FROM [TableAccounts] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {session.TableAccountId}")
            .SingleAsync(cancellationToken);
        if (session.TableAccount.Status != TableAccountStatus.Open)
            throw new TableOperationException(409, "The table account is not open.");

        var basket = await database.TableOrderItems.Include(row => row.Product)
            .Where(row => row.ParticipantId == participant.Id).OrderBy(row => row.Id).ToArrayAsync(cancellationToken);
        if (basket.Length == 0) throw new TableOperationException(409, "The participant basket is empty.");
        if (basket.Any(row => !row.Product.Available || row.Product.DeletedAt is not null))
            throw new TableOperationException(409, "A basket product is no longer available.");
        var prices = basket.Select(row => PriceCents.TryCreate(row.Product.PriceCents, out var price)
            ? new OrderLinePriceInput(price, row.Quantity)
            : throw new TableOperationException(422, "Order total is outside the supported range.")).ToArray();
        if (!OrderPricing.TryCalculate(prices, out var totals))
            throw new TableOperationException(422, "Order total is outside the supported range.");

        var now = clock.UtcNow;
        var trackingToken = tokens.Generate();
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
            TrackingTokenHash = tokens.Hash(trackingToken),
            CreatedAt = now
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
        return ToTableOrderView(order, trackingToken);
    }

    public async Task<TableOrdersView> GetTableOrdersAsync(Guid tableId, CancellationToken cancellationToken)
    {
        var accountId = await database.TableAccounts.AsNoTracking()
            .Where(row => row.DiningTableId == tableId && row.Status != TableAccountStatus.Closed)
            .Select(row => (Guid?)row.Id).SingleOrDefaultAsync(cancellationToken);
        if (accountId is null) throw new TableOperationException(404, "No active table account was found.");
        var orders = await database.Orders.AsNoTracking().Include(row => row.Items)
            .Where(row => row.TableAccountId == accountId && row.Status != OrderStatus.Cancelled)
            .OrderBy(row => row.CreatedAt).ThenBy(row => row.Id).ToArrayAsync(cancellationToken);
        var views = orders.Select(order => ToTableOrderView(order)).ToArray();
        return new TableOrdersView(views, views.Sum(order => (long)order.TotalCents));
    }

    public async Task<TableBatchResult> SendTableOrdersToKitchenAsync(Guid tableId, Guid userId, string role, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var account = await LockActiveAccountAsync(tableId, cancellationToken);
        var orders = await database.Orders.Where(row => row.TableAccountId == account.Id && row.Status == OrderStatus.PendingWaitress)
            .OrderBy(row => row.Id).ToArrayAsync(cancellationToken);
        var now = clock.UtcNow;
        var approverRole = Enum.TryParse<UserRole>(role, true, out var parsedRole) ? parsedRole : UserRole.Waiter;
        foreach (var order in orders)
        {
            var updated = await database.Orders.Where(row => row.Id == order.Id && row.Status == OrderStatus.PendingWaitress)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Status, OrderStatus.SentToKitchen)
                    .SetProperty(row => row.ApprovedByUserId, userId)
                    .SetProperty(row => row.ApprovedByRole, approverRole)
                    .SetProperty(row => row.ApprovedAt, now), cancellationToken);
            if (updated != 1) throw new TableOperationException(409, "A table order changed during the batch operation.");
        }
        await transaction.CommitAsync(cancellationToken);
        return new TableBatchResult(orders.Length);
    }

    public async Task<TableBatchResult> CancelTableOrdersAsync(Guid tableId, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var account = await LockActiveAccountAsync(tableId, cancellationToken);
        var orders = await database.Orders.Where(row => row.TableAccountId == account.Id
            && (row.Status == OrderStatus.PendingWaitress || row.Status == OrderStatus.SentToKitchen))
            .OrderBy(row => row.Id).ToArrayAsync(cancellationToken);
        var now = clock.UtcNow;
        foreach (var order in orders)
        {
            var priorStatus = order.Status;
            var updated = await database.Orders.Where(row => row.Id == order.Id && row.Status == priorStatus)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Status, OrderStatus.Cancelled)
                    .SetProperty(row => row.CancelledAt, now), cancellationToken);
            if (updated != 1) throw new TableOperationException(409, "A table order changed during the batch operation.");
        }
        await transaction.CommitAsync(cancellationToken);
        return new TableBatchResult(orders.Length);
    }

    public async Task<TableAccountView?> GetParticipantAccountAsync(Guid sessionId, string participantToken, CancellationToken cancellationToken)
    {
        if (await FindParticipantAsync(sessionId, participantToken, cancellationToken) is null) return null;
        var session = await database.TableOrderSessions.AsNoTracking().SingleOrDefaultAsync(row => row.Id == sessionId, cancellationToken)
            ?? throw new TableOperationException(404, "Session not found.");
        var account = await database.TableAccounts.AsNoTracking().SingleAsync(row => row.Id == session.TableAccountId, cancellationToken);
        return await BuildAccountViewAsync(account.Id, false, cancellationToken);
    }

    public async Task<TableAccountView> RequestAccountCloseAsync(Guid sessionId, string participantToken, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var session = await database.TableOrderSessions
            .FromSqlInterpolated($"SELECT * FROM [TableOrderSessions] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {sessionId}")
            .Include(row => row.TableAccount).SingleOrDefaultAsync(cancellationToken)
            ?? throw new TableOperationException(404, "Session not found.");
        if (await FindParticipantAsync(sessionId, participantToken, cancellationToken) is null)
            throw new TableOperationException(404, "Participant or session not found.");
        var account = session.TableAccount;
        if (account.Status == TableAccountStatus.Closed) throw new TableOperationException(409, "The table account is already closed.");
        var hasBasketItems = await database.TableOrderItems.AnyAsync(item => item.Participant.SessionId == sessionId
            && item.Participant.IsActive, cancellationToken);
        if (hasBasketItems) throw new TableOperationException(409, "Active participant baskets must be empty.");
        if (account.Status == TableAccountStatus.Open)
        {
            account.Status = TableAccountStatus.CloseRequested;
            account.CloseRequestedAt = clock.UtcNow;
            await database.SaveChangesAsync(cancellationToken);
        }
        var result = await BuildAccountViewAsync(account.Id, false, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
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

    public async Task<TableAccountView> GetWaiterAccountAsync(Guid tableId, CancellationToken cancellationToken)
    {
        var account = await database.TableAccounts.AsNoTracking().Where(row => row.DiningTableId == tableId && row.Status != TableAccountStatus.Closed)
            .Select(row => (Guid?)row.Id).SingleOrDefaultAsync(cancellationToken)
            ?? throw new TableOperationException(404, "No active table account was found.");
        return await BuildAccountViewAsync(account, true, cancellationToken);
    }

    public async Task<TableAccountView> CloseAccountAsync(Guid tableId, Guid userId, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await database.TableOrderSessions
            .FromSqlInterpolated($"SELECT * FROM [TableOrderSessions] WITH (UPDLOCK, HOLDLOCK) WHERE [DiningTableId] = {tableId} AND [IsActive] = 1")
            .SingleOrDefaultAsync(cancellationToken);
        var account = await database.TableAccounts
            .FromSqlInterpolated($"SELECT * FROM [TableAccounts] WITH (UPDLOCK, HOLDLOCK) WHERE [DiningTableId] = {tableId} AND [Status] IN (N'OPEN', N'CLOSE_REQUESTED')")
            .Include(row => row.Sessions).SingleOrDefaultAsync(cancellationToken)
            ?? throw new TableOperationException(404, "No active table account was found.");
        if (account.Status != TableAccountStatus.CloseRequested) throw new TableOperationException(409, "The table account has no close request.");
        var total = await database.Orders.Where(row => row.TableAccountId == account.Id && row.Status != OrderStatus.Cancelled)
            .SumAsync(row => (long?)row.TotalCents, cancellationToken) ?? 0L;
        if (!AccountTotalJsonNumber.TryCreate(total, out _))
            throw new TableOperationException(422, "Account total is outside the supported JSON range.");
        account.Status = TableAccountStatus.Closed;
        account.FinalTotalCents = total;
        account.ClosedAt = clock.UtcNow;
        account.ClosedByUserId = userId;
        foreach (var session in account.Sessions.Where(row => row.IsActive))
        {
            session.IsActive = false;
            session.EndedAt = account.ClosedAt;
        }
        await database.SaveChangesAsync(cancellationToken);
        var result = await BuildAccountViewAsync(account.Id, true, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private async Task<TableAccountView> BuildAccountViewAsync(Guid accountId, bool includePeople, CancellationToken cancellationToken)
    {
        var account = await database.TableAccounts.AsNoTracking().SingleAsync(row => row.Id == accountId, cancellationToken);
        var total = account.Status == TableAccountStatus.Closed && account.FinalTotalCents.HasValue
            ? account.FinalTotalCents.Value
            : await database.Orders.Where(row => row.TableAccountId == accountId && row.Status != OrderStatus.Cancelled)
                .SumAsync(row => (long?)row.TotalCents, cancellationToken) ?? 0L;
        if (!AccountTotalJsonNumber.TryCreate(total, out _))
            throw new TableOperationException(422, "Account total is outside the supported JSON range.");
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
                throw new TableOperationException(422, "Participant total is outside the supported JSON range.");
        }
        return new TableAccountView(accountId, AccountStatusName(account.Status), total, orders, people);
    }

    public async Task<(TableSessionView View, Guid ItemId)> AddItemAsync(Guid sessionId, string participantToken, int expectedRevision, AddTableItem item, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var (session, participant) = await GetWritableSessionAsync(sessionId, participantToken, expectedRevision, cancellationToken);
        var product = await database.Products.SingleOrDefaultAsync(row => row.Id == item.ProductId && row.Available && row.DeletedAt == null, cancellationToken)
            ?? throw new TableOperationException(409, "Product is unavailable.");
        var basketItem = await database.TableOrderItems.SingleOrDefaultAsync(row => row.ParticipantId == participant.Id && row.ProductId == product.Id, cancellationToken);
        if (basketItem is null)
        {
            basketItem = new TableOrderItem { ParticipantId = participant.Id, ProductId = product.Id, Quantity = item.Quantity, Observation = item.Observation, UpdatedAt = clock.UtcNow };
            database.TableOrderItems.Add(basketItem);
        }
        else
        {
            basketItem.Quantity = item.Quantity;
            basketItem.Observation = item.Observation;
            basketItem.UpdatedAt = clock.UtcNow;
        }
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (await BuildSessionViewAsync(sessionId, cancellationToken), basketItem.Id);
    }

    public async Task<TableSessionView?> UpdateObservationAsync(Guid sessionId, string participantToken, int expectedRevision, string? observation, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var (session, participant) = await GetWritableSessionAsync(sessionId, participantToken, expectedRevision, cancellationToken);
        participant.Observation = string.IsNullOrEmpty(observation) ? null : observation;
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await BuildSessionViewAsync(sessionId, cancellationToken);
    }

    public async Task<bool> DeleteItemAsync(Guid sessionId, string participantToken, int expectedRevision, Guid itemId, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var (session, participant) = await GetWritableSessionAsync(sessionId, participantToken, expectedRevision, cancellationToken);
        var item = await database.TableOrderItems.SingleOrDefaultAsync(row => row.Id == itemId && row.ParticipantId == participant.Id, cancellationToken);
        if (item is null) return false;
        database.TableOrderItems.Remove(item);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> LeaveAsync(Guid sessionId, string participantToken, int expectedRevision, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var (session, participant) = await GetWritableSessionAsync(sessionId, participantToken, expectedRevision, cancellationToken);
        var items = await database.TableOrderItems.Where(row => row.ParticipantId == participant.Id).ToArrayAsync(cancellationToken);
        database.TableOrderItems.RemoveRange(items);
        participant.IsActive = false;
        participant.LeftAt = clock.UtcNow;
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private async Task<(TableOrderSession Session, TableOrderParticipant Participant)> GetWritableSessionAsync(
        Guid sessionId, string token, int expectedRevision, CancellationToken cancellationToken)
    {
        var updated = await database.TableOrderSessions.Where(row => row.Id == sessionId && row.IsActive && row.Revision == expectedRevision)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Revision, expectedRevision + 1), cancellationToken);
        if (updated != 1)
        {
            var exists = await database.TableOrderSessions.AnyAsync(row => row.Id == sessionId && row.IsActive, cancellationToken);
            throw new TableOperationException(exists ? 409 : 404, exists ? "Session revision is stale." : "Session not found.");
        }
        var participant = await FindParticipantAsync(sessionId, token, cancellationToken)
            ?? throw new TableOperationException(404, "Participant or session not found.");
        var session = await database.TableOrderSessions.Include(row => row.TableAccount)
            .SingleOrDefaultAsync(row => row.Id == sessionId && row.IsActive, cancellationToken)
            ?? throw new TableOperationException(404, "Session not found.");
        if (session.TableAccount.Status != TableAccountStatus.Open) throw new TableOperationException(409, "The table account is not open.");
        return (session, participant);
    }

    private async Task<TableOrderParticipant?> FindParticipantAsync(Guid sessionId, string token, CancellationToken cancellationToken)
    {
        var hash = tokens.Hash(token);
        return await database.TableOrderParticipants.SingleOrDefaultAsync(row => row.SessionId == sessionId
            && row.TokenHash == hash && row.IsActive, cancellationToken);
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
            .FromSqlInterpolated($"SELECT * FROM [TableAccounts] WITH (UPDLOCK, HOLDLOCK) WHERE [DiningTableId] = {tableId} AND [Status] IN (N'OPEN', N'CLOSE_REQUESTED')")
            .SingleOrDefaultAsync(cancellationToken)
        ?? throw new TableOperationException(404, "No active table account was found.");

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

    private static CreatedTable Created(DiningTable table, string token) => new(table.Id, table.Label, "/mesa/" + token);
}
