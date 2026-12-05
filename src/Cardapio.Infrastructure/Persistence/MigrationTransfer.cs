using System.Reflection;
using Cardapio.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cardapio.Infrastructure.Persistence;

public sealed record MigrationDataSet(
    MigrationInventory SourceInventory,
    List<User> Users,
    List<RefreshTokenFamily> RefreshTokenFamilies,
    List<RefreshToken> RefreshTokens,
    List<Category> Categories,
    List<Product> Products,
    List<DiningTable> DiningTables,
    List<TableAccount> TableAccounts,
    List<TableOrderSession> TableOrderSessions,
    List<TableOrderParticipant> TableOrderParticipants,
    List<TableOrderItem> TableOrderItems,
    List<Order> Orders,
    List<OrderItem> OrderItems);

/// <summary>
/// Offline transfer between prepared databases. The caller must freeze source writes and keep a verified backup.
/// The destination is written only inside one transaction and must have no application rows.
/// </summary>
public static class MigrationTransfer
{
    public static async Task<MigrationInventory> CopyAsync(DbContext source, DbContext target,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var data = await ExportAsync(source, cancellationToken);
        return await ImportCoreAsync(target, data, source, cancellationToken);
    }

    public static async Task<MigrationDataSet> ExportAsync(DbContext source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var before = await MigrationAudit.CaptureAsync(source, cancellationToken);
        var data = new MigrationDataSet(before,
            await ReadAsync<User>(source, cancellationToken),
            await ReadAsync<RefreshTokenFamily>(source, cancellationToken),
            await ReadAsync<RefreshToken>(source, cancellationToken),
            await ReadAsync<Category>(source, cancellationToken),
            await ReadAsync<Product>(source, cancellationToken),
            await ReadAsync<DiningTable>(source, cancellationToken),
            await ReadAsync<TableAccount>(source, cancellationToken),
            await ReadAsync<TableOrderSession>(source, cancellationToken),
            await ReadAsync<TableOrderParticipant>(source, cancellationToken),
            await ReadAsync<TableOrderItem>(source, cancellationToken),
            await ReadAsync<Order>(source, cancellationToken),
            await ReadAsync<OrderItem>(source, cancellationToken));
        var after = await MigrationAudit.CaptureAsync(source, cancellationToken);
        if (MigrationAudit.Compare(before, after).Count != 0)
        {
            throw new InvalidOperationException("Source data changed during export. Freeze writes and retry.");
        }

        return data;
    }

    public static async Task<MigrationInventory> ImportAsync(DbContext target, MigrationDataSet data,
        CancellationToken cancellationToken = default)
        => await ImportCoreAsync(target, data, null, cancellationToken);

    private static async Task<MigrationInventory> ImportCoreAsync(DbContext target, MigrationDataSet data,
        DbContext? source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(data);
        if ((await target.Database.GetPendingMigrationsAsync(cancellationToken)).Any())
        {
            throw new InvalidOperationException("Destination migrations are pending.");
        }

        await using var transaction = await target.Database.BeginTransactionAsync(cancellationToken);
        var empty = await MigrationAudit.CaptureAsync(target, cancellationToken);
        if (empty.Tables.Any(table => table.Count != 0))
        {
            throw new InvalidOperationException("Destination must have no application rows.");
        }

        await InsertAsync(target, data.Users, cancellationToken);
        await InsertAsync(target, data.Categories, cancellationToken);
        await InsertAsync(target, data.DiningTables, cancellationToken);
        await InsertAsync(target, data.Products, cancellationToken);
        await InsertAsync(target, data.RefreshTokenFamilies, cancellationToken);

        var replacements = data.RefreshTokens
            .Where(token => token.ReplacedByTokenId is not null)
            .ToDictionary(token => token.Id, token => token.ReplacedByTokenId);
        foreach (var token in data.RefreshTokens)
        {
            token.ReplacedByTokenId = null;
        }
        await InsertAsync(target, data.RefreshTokens, cancellationToken);
        foreach (var token in data.RefreshTokens)
        {
            if (replacements.TryGetValue(token.Id, out var replacement))
            {
                token.ReplacedByTokenId = replacement;
            }
        }
        await target.SaveChangesAsync(cancellationToken);

        await InsertAsync(target, data.TableAccounts, cancellationToken);
        await InsertAsync(target, data.TableOrderSessions, cancellationToken);
        await InsertAsync(target, data.TableOrderParticipants, cancellationToken);
        await InsertAsync(target, data.TableOrderItems, cancellationToken);
        await InsertAsync(target, data.Orders, cancellationToken);
        await InsertAsync(target, data.OrderItems, cancellationToken);

        target.ChangeTracker.Clear();
        var actual = await MigrationAudit.CaptureAsync(target, cancellationToken);
        if (MigrationAudit.Compare(data.SourceInventory, actual).Count != 0)
        {
            throw new InvalidOperationException("Destination verification failed. Import rolled back.");
        }

        if (source is not null && MigrationAudit.Compare(data.SourceInventory,
                await MigrationAudit.CaptureAsync(source, cancellationToken)).Count != 0)
        {
            throw new InvalidOperationException("Source data changed during copy. Import rolled back.");
        }

        await transaction.CommitAsync(cancellationToken);
        return actual;
    }

    private static Task<List<T>> ReadAsync<T>(DbContext database, CancellationToken cancellationToken) where T : class =>
        database.Set<T>().AsNoTracking().ToListAsync(cancellationToken);

    private static async Task InsertAsync<T>(DbContext database, List<T> rows,
        CancellationToken cancellationToken) where T : class
    {
        foreach (var row in rows)
        {
            NormalizeDates(row);
        }
        database.Set<T>().AddRange(rows);
        await database.SaveChangesAsync(cancellationToken);
    }

    private static void NormalizeDates<T>(T row) where T : class
    {
        foreach (var property in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.CanWrite && property.GetValue(row) is DateTimeOffset value)
            {
                var utcTicks = value.ToUniversalTime().Ticks;
                property.SetValue(row, new DateTimeOffset(utcTicks / 10 * 10, TimeSpan.Zero));
            }
        }
    }
}
