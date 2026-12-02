using System.Data;
using Cardapio.Application.Security;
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
        return new TableSessionView(session.Id, session.DiningTableId, session.TableAccountId, session.Revision,
            views, Array.Empty<object>(), views.SelectMany(row => row.Basket).Sum(item => item.LineTotalCents));
    }

    private static CreatedTable Created(DiningTable table, string token) => new(table.Id, table.Label, "/mesa/" + token);
}
