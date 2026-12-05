using System.Globalization;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using Cardapio.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cardapio.Infrastructure.Persistence;

public sealed record MigrationTableFingerprint(string Name, long Count, string Sha256);

public sealed record MigrationInventory(
    IReadOnlyList<MigrationTableFingerprint> Tables,
    long OrderTotalCents,
    long OrderItemLineTotalCents,
    long ClosedAccountTotalCents);

public sealed record MigrationDifference(string Table, string Field);

/// <summary>
/// Read-only inventory for checking a separately copied database. No row data or token hash is returned.
/// Run only while writes are frozen or against consistent source and target snapshots.
/// </summary>
public static class MigrationAudit
{
    public static async Task<MigrationInventory> CaptureAsync(DbContext database, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);

        var tables = new[]
        {
            await CaptureTableAsync<User>(database, value => value.Id, cancellationToken),
            await CaptureTableAsync<RefreshTokenFamily>(database, value => value.Id, cancellationToken),
            await CaptureTableAsync<RefreshToken>(database, value => value.Id, cancellationToken),
            await CaptureTableAsync<Category>(database, value => value.Id, cancellationToken),
            await CaptureTableAsync<Product>(database, value => value.Id, cancellationToken),
            await CaptureTableAsync<DiningTable>(database, value => value.Id, cancellationToken),
            await CaptureTableAsync<TableAccount>(database, value => value.Id, cancellationToken),
            await CaptureTableAsync<TableOrderSession>(database, value => value.Id, cancellationToken),
            await CaptureTableAsync<TableOrderParticipant>(database, value => value.Id, cancellationToken),
            await CaptureTableAsync<TableOrderItem>(database, value => value.Id, cancellationToken),
            await CaptureTableAsync<Order>(database, value => value.Id, cancellationToken),
            await CaptureTableAsync<OrderItem>(database, value => value.Id, cancellationToken)
        };

        var orderTotal = await database.Set<Order>().SumAsync(value => (long)value.TotalCents, cancellationToken);
        var itemTotal = await database.Set<OrderItem>().SumAsync(value => (long)value.LineTotalCents, cancellationToken);
        var closedTotal = await database.Set<TableAccount>()
            .Where(value => value.Status == TableAccountStatus.Closed)
            .SumAsync(value => value.FinalTotalCents ?? 0L, cancellationToken);

        return new MigrationInventory(tables, orderTotal, itemTotal, closedTotal);
    }

    public static IReadOnlyList<MigrationDifference> Compare(MigrationInventory source, MigrationInventory target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);

        var differences = new List<MigrationDifference>();
        var sourceTables = source.Tables.ToDictionary(value => value.Name, StringComparer.Ordinal);
        var targetTables = target.Tables.ToDictionary(value => value.Name, StringComparer.Ordinal);
        foreach (var name in sourceTables.Keys.Union(targetTables.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!sourceTables.TryGetValue(name, out var left) || !targetTables.TryGetValue(name, out var right))
            {
                differences.Add(new MigrationDifference(name, "MissingTable"));
                continue;
            }

            if (left.Count != right.Count)
            {
                differences.Add(new MigrationDifference(name, "Count"));
            }

            if (!StringComparer.Ordinal.Equals(left.Sha256, right.Sha256))
            {
                differences.Add(new MigrationDifference(name, "Sha256"));
            }
        }

        if (source.OrderTotalCents != target.OrderTotalCents)
        {
            differences.Add(new MigrationDifference("Totals", nameof(MigrationInventory.OrderTotalCents)));
        }

        if (source.OrderItemLineTotalCents != target.OrderItemLineTotalCents)
        {
            differences.Add(new MigrationDifference("Totals", nameof(MigrationInventory.OrderItemLineTotalCents)));
        }

        if (source.ClosedAccountTotalCents != target.ClosedAccountTotalCents)
        {
            differences.Add(new MigrationDifference("Totals", nameof(MigrationInventory.ClosedAccountTotalCents)));
        }

        return differences;
    }

    private static async Task<MigrationTableFingerprint> CaptureTableAsync<T>(
        DbContext database, Expression<Func<T, Guid>> id, CancellationToken cancellationToken) where T : class
    {
        var properties = database.Model.FindEntityType(typeof(T))?.GetProperties()
            .OrderBy(value => value.Name, StringComparer.Ordinal)
            .Select(value => value.PropertyInfo ?? throw new InvalidOperationException("Migration audit cannot read a shadow property."))
            .ToArray() ?? throw new InvalidOperationException("Migration audit requires the mapped entity type.");

        var getId = id.Compile();
        var rows = new List<(string Id, byte[] Digest)>();
        await foreach (var row in database.Set<T>().AsNoTracking().AsAsyncEnumerable()
            .WithCancellation(cancellationToken))
        {
            using var rowHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var property in properties)
            {
                var value = property.GetValue(row);
                var canonical = value switch
                {
                    null => null,
                    DateTimeOffset timestamp => new DateTimeOffset(
                        timestamp.ToUniversalTime().Ticks / 10 * 10, TimeSpan.Zero)
                        .ToString("O", CultureInfo.InvariantCulture),
                    Guid guid => guid.ToString("D"),
                    bool boolean => boolean ? "true" : "false",
                    Enum enumeration => Convert.ToInt64(enumeration, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
                    IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                    _ => value.ToString()
                };
                Append(rowHash, property.Name);
                Append(rowHash, canonical);
            }
            rows.Add((getId(row).ToString("D"), rowHash.GetHashAndReset()));
        }

        using var tableHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var row in rows.OrderBy(value => value.Id, StringComparer.Ordinal))
        {
            tableHash.AppendData(row.Digest);
        }

        return new MigrationTableFingerprint(typeof(T).Name, rows.Count,
            Convert.ToHexStringLower(tableHash.GetHashAndReset()));
    }

    private static void Append(IncrementalHash hash, string? value)
    {
        if (value is null)
        {
            hash.AppendData([0]);
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(value);
        hash.AppendData([1]);
        hash.AppendData(BitConverter.GetBytes(bytes.Length));
        hash.AppendData(bytes);
    }
}
