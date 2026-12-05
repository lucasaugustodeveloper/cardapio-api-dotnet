using Cardapio.Domain;
using Cardapio.Infrastructure.Persistence;
using Cardapio.Infrastructure.PostgreSql.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Cardapio.IntegrationTests;

[Collection("PostgreSQL integration")]
public sealed class MigrationTransferContractTests
{
    [Theory]
    [InlineData(PersistenceProvider.SqlServer, PersistenceProvider.PostgreSql)]
    [InlineData(PersistenceProvider.PostgreSql, PersistenceProvider.SqlServer)]
    public async Task Export_and_import_preserve_complete_history_and_money(
        PersistenceProvider sourceProvider, PersistenceProvider targetProvider)
    {
        await using var source = CreateTemporaryDatabase(sourceProvider);
        await using var target = CreateTemporaryDatabase(targetProvider);
        try
        {
            await source.Database.MigrateAsync();
            await target.Database.MigrateAsync();
            await SeedHistoryAsync(source);
            var expected = await MigrationAudit.CaptureAsync(source);

            var export = await MigrationTransfer.ExportAsync(source);
            await MigrationTransfer.ImportAsync(target, export);

            var actual = await MigrationAudit.CaptureAsync(target);
            Assert.Empty(MigrationAudit.Compare(expected, actual));
            var order = await target.Set<Order>().SingleAsync();
            var item = await target.Set<OrderItem>().SingleAsync();
            var account = await target.Set<TableAccount>().SingleAsync();
            var tokens = await target.Set<RefreshToken>().OrderBy(value => value.CreatedAt).ToArrayAsync();
            Assert.Equal(1500, order.TotalCents);
            Assert.Equal(1500, item.LineTotalCents);
            Assert.Equal("Historic product", item.ProductNameSnapshot);
            Assert.Equal(1500, account.FinalTotalCents);
            Assert.Equal(tokens[1].Id, tokens[0].ReplacedByTokenId);
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_764_892_800), order.CreatedAt);
        }
        finally
        {
            await target.Database.EnsureDeletedAsync();
            await source.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    public async Task Import_rolls_back_all_rows_when_a_late_relationship_fails()
    {
        await using var source = CreateTemporaryDatabase(PersistenceProvider.SqlServer);
        await using var target = CreateTemporaryDatabase(PersistenceProvider.PostgreSql);
        try
        {
            await source.Database.MigrateAsync();
            await target.Database.MigrateAsync();
            await SeedHistoryAsync(source);
            var export = await MigrationTransfer.ExportAsync(source);
            export.OrderItems.Single().OrderId = Guid.NewGuid();

            await Assert.ThrowsAsync<DbUpdateException>(() => MigrationTransfer.ImportAsync(target, export));

            target.ChangeTracker.Clear();
            var inventory = await MigrationAudit.CaptureAsync(target);
            Assert.All(inventory.Tables, table => Assert.Equal(0, table.Count));
        }
        finally
        {
            await target.Database.EnsureDeletedAsync();
            await source.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    public async Task Import_rejects_nonempty_destination_without_writing()
    {
        await using var source = CreateTemporaryDatabase(PersistenceProvider.SqlServer);
        await using var target = CreateTemporaryDatabase(PersistenceProvider.PostgreSql);
        try
        {
            await source.Database.MigrateAsync();
            await target.Database.MigrateAsync();
            await SeedHistoryAsync(source);
            target.Set<Category>().Add(new Category { Name = "Existing", CreatedAt = DateTimeOffset.UtcNow });
            await target.SaveChangesAsync();
            var before = await MigrationAudit.CaptureAsync(target);

            var export = await MigrationTransfer.ExportAsync(source);
            await Assert.ThrowsAsync<InvalidOperationException>(() => MigrationTransfer.ImportAsync(target, export));

            target.ChangeTracker.Clear();
            Assert.Empty(MigrationAudit.Compare(before, await MigrationAudit.CaptureAsync(target)));
        }
        finally
        {
            await target.Database.EnsureDeletedAsync();
            await source.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    public async Task Import_rolls_back_when_the_destination_inventory_differs()
    {
        await using var source = CreateTemporaryDatabase(PersistenceProvider.SqlServer);
        await using var target = CreateTemporaryDatabase(PersistenceProvider.PostgreSql);
        try
        {
            await source.Database.MigrateAsync();
            await target.Database.MigrateAsync();
            await SeedHistoryAsync(source);
            var export = await MigrationTransfer.ExportAsync(source);
            export.OrderItems.Single().ProductNameSnapshot = "Changed during transfer";

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                MigrationTransfer.ImportAsync(target, export));
            Assert.Contains("verification failed", error.Message);

            target.ChangeTracker.Clear();
            var inventory = await MigrationAudit.CaptureAsync(target);
            Assert.All(inventory.Tables, table => Assert.Equal(0, table.Count));
        }
        finally
        {
            await target.Database.EnsureDeletedAsync();
            await source.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    public async Task Return_copy_preserves_writes_made_after_cutover()
    {
        await using var original = CreateTemporaryDatabase(PersistenceProvider.SqlServer);
        await using var newPrimary = CreateTemporaryDatabase(PersistenceProvider.PostgreSql);
        await using var returnDatabase = CreateTemporaryDatabase(PersistenceProvider.SqlServer);
        try
        {
            await original.Database.MigrateAsync();
            await newPrimary.Database.MigrateAsync();
            await returnDatabase.Database.MigrateAsync();
            await SeedHistoryAsync(original);

            await MigrationTransfer.CopyAsync(original, newPrimary);
            newPrimary.Set<Category>().Add(new Category
            {
                Name = "Created after cutover",
                CreatedAt = DateTimeOffset.FromUnixTimeSeconds(1_764_892_900)
            });
            await newPrimary.SaveChangesAsync();
            newPrimary.ChangeTracker.Clear();
            Assert.NotEmpty(MigrationAudit.Compare(await MigrationAudit.CaptureAsync(original),
                await MigrationAudit.CaptureAsync(newPrimary)));

            await MigrationTransfer.CopyAsync(newPrimary, returnDatabase);

            Assert.Empty(MigrationAudit.Compare(await MigrationAudit.CaptureAsync(newPrimary),
                await MigrationAudit.CaptureAsync(returnDatabase)));
            Assert.Equal(2, await returnDatabase.Set<Category>().CountAsync());
        }
        finally
        {
            await returnDatabase.Database.EnsureDeletedAsync();
            await newPrimary.Database.EnsureDeletedAsync();
            await original.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    public async Task Backup_copy_restores_source_history_into_a_fresh_database()
    {
        await using var original = CreateTemporaryDatabase(PersistenceProvider.SqlServer);
        await using var backup = CreateTemporaryDatabase(PersistenceProvider.SqlServer);
        await using var restored = CreateTemporaryDatabase(PersistenceProvider.SqlServer);
        try
        {
            await original.Database.MigrateAsync();
            await backup.Database.MigrateAsync();
            await restored.Database.MigrateAsync();
            await SeedHistoryAsync(original);
            var expected = await MigrationAudit.CaptureAsync(original);

            await MigrationTransfer.CopyAsync(original, backup);
            await MigrationTransfer.CopyAsync(backup, restored);

            Assert.Empty(MigrationAudit.Compare(expected, await MigrationAudit.CaptureAsync(restored)));
        }
        finally
        {
            await restored.Database.EnsureDeletedAsync();
            await backup.Database.EnsureDeletedAsync();
            await original.Database.EnsureDeletedAsync();
        }
    }

    private static DbContext CreateTemporaryDatabase(PersistenceProvider provider)
    {
        var name = $"CardapioMigrationTests_{Guid.NewGuid():N}";
        if (provider == PersistenceProvider.PostgreSql)
        {
            var connection = $"Host=127.0.0.1;Port=5433;Database={name};Username=postgres";
            return new PostgreSqlDbContext(new DbContextOptionsBuilder<PostgreSqlDbContext>()
                .UseNpgsql(connection).Options);
        }

        var settings = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.Development.json", optional: false).Build();
        var configured = settings.GetConnectionString("Test")
            ?? throw new InvalidOperationException("A conexão SQL Server de teste é obrigatória.");
        var builder = new SqlConnectionStringBuilder(configured);
        if (builder.InitialCatalog != "CardapioTests")
        {
            throw new InvalidOperationException("A conexão SQL Server deve apontar a CardapioTests.");
        }
        builder.InitialCatalog = name;
        return new CardapioDbContext(new DbContextOptionsBuilder<CardapioDbContext>()
            .UseSqlServer(builder.ConnectionString).Options);
    }

    private static async Task SeedHistoryAsync(DbContext database)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_764_892_800).AddTicks(7);
        var user = new User
        {
            Name = "Migration",
            Email = $"migration-{Guid.NewGuid():N}@example.com",
            PasswordHash = "password-hash",
            Role = UserRole.Waiter,
            CreatedAt = now
        };
        var family = new RefreshTokenFamily
        {
            User = user,
            CreatedAt = now,
            AbsoluteExpiresAt = now.AddDays(30)
        };
        var oldToken = new RefreshToken
        {
            Family = family,
            TokenHash = new string('a', 64),
            CreatedAt = now,
            ExpiresAt = now.AddDays(7)
        };
        var newToken = new RefreshToken
        {
            Family = family,
            TokenHash = new string('b', 64),
            CreatedAt = now.AddSeconds(1),
            ExpiresAt = now.AddDays(7)
        };
        oldToken.ReplacedByToken = newToken;
        var category = new Category { Name = "Historic category", CreatedAt = now };
        var product = new Product
        {
            Category = category,
            Name = "Current product",
            PriceCents = 2000,
            DeletedAt = now.AddDays(1),
            CreatedAt = now
        };
        var table = new DiningTable
        {
            Label = "Historic table",
            QrTokenHash = new string('c', 64),
            CreatedAt = now
        };
        var account = new TableAccount
        {
            DiningTable = table,
            ClosedByUser = user,
            Status = TableAccountStatus.Closed,
            OpenedAt = now,
            ClosedAt = now.AddHours(2),
            FinalTotalCents = 1500
        };
        var session = new TableOrderSession
        {
            DiningTable = table,
            TableAccount = account,
            IsActive = false,
            Revision = 4,
            CreatedAt = now,
            EndedAt = now.AddHours(2)
        };
        var participant = new TableOrderParticipant
        {
            Session = session,
            Name = "Guest",
            TokenHash = new string('d', 64),
            IsActive = false,
            JoinedAt = now,
            LeftAt = now.AddHours(2)
        };
        var basket = new TableOrderItem
        {
            Participant = participant,
            Product = product,
            Quantity = 1,
            UpdatedAt = now
        };
        var order = new Order
        {
            DiningTable = table,
            TableAccount = account,
            Session = session,
            Participant = participant,
            ApprovedByUser = user,
            ApprovedByRole = UserRole.Waiter,
            Status = OrderStatus.Delivered,
            SubtotalCents = 1500,
            TotalCents = 1500,
            TrackingTokenHash = new string('e', 64),
            CreatedAt = now,
            ApprovedAt = now.AddMinutes(1),
            DeliveredAt = now.AddMinutes(10)
        };
        var item = new OrderItem
        {
            Order = order,
            Product = product,
            Participant = participant,
            ProductNameSnapshot = "Historic product",
            ParticipantNameSnapshot = "Guest",
            UnitPriceCents = 1500,
            LineTotalCents = 1500,
            Quantity = 1
        };
        database.AddRange(oldToken, newToken, basket, item);
        await database.SaveChangesAsync();
        database.ChangeTracker.Clear();
    }
}
