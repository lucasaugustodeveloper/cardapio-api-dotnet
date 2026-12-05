using Cardapio.Application.Identity;
using Cardapio.Application.Orders;
using Cardapio.Application.Tables;
using Cardapio.Domain;
using Cardapio.Infrastructure.Persistence;
using Cardapio.Infrastructure.PostgreSql.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Cardapio.IntegrationTests;

[Collection("PostgreSQL integration")]
public sealed class ProviderPersistenceContractTests(PostgreSqlIdentityDatabaseFixture fixture)
    : IClassFixture<PostgreSqlIdentityDatabaseFixture>
{
    [Theory]
    [InlineData(PersistenceProvider.SqlServer)]
    [InlineData(PersistenceProvider.PostgreSql)]
    public async Task Parallel_refresh_replay_revokes_the_whole_family(PersistenceProvider provider)
    {
        Assert.NotNull(fixture);
        using var factory = new ProviderContractWebApplicationFactory(provider);
        var now = DateTimeOffset.UtcNow;
        var user = new User
        {
            Name = "Provider refresh",
            Email = $"provider-refresh-{Guid.NewGuid():N}@example.com",
            PasswordHash = "test-only-hash",
            Role = UserRole.Waiter,
            CreatedAt = now
        };
        var original = TokenHash();
        var replacements = new[] { TokenHash(), TokenHash() };
        try
        {
            using (var scope = factory.Services.CreateScope())
            {
                var database = GetDatabase(scope.ServiceProvider, provider);
                database.Set<User>().Add(user);
                await database.SaveChangesAsync();
                await scope.ServiceProvider.GetRequiredService<IIdentityStore>().CreateRefreshFamilyAsync(
                    user.Id, original, now, now.AddDays(30), now.AddDays(7), CancellationToken.None);
            }

            async Task<RefreshRotationResult> RotateAsync(string replacement)
            {
                using var scope = factory.Services.CreateScope();
                return await scope.ServiceProvider.GetRequiredService<IIdentityStore>().RotateRefreshTokenAsync(
                    original, replacement, now.AddMinutes(1), CancellationToken.None);
            }

            var rotations = await Task.WhenAll(replacements.Select(RotateAsync));
            Assert.Single(rotations, value => value.User?.Id == user.Id);
            Assert.Single(rotations, value => value.ReuseDetected);

            using (var scope = factory.Services.CreateScope())
            {
                var store = scope.ServiceProvider.GetRequiredService<IIdentityStore>();
                foreach (var replacement in replacements)
                {
                    var rejected = await store.RotateRefreshTokenAsync(replacement, TokenHash(),
                        now.AddMinutes(2), CancellationToken.None);
                    Assert.Null(rejected.User);
                }
                var database = GetDatabase(scope.ServiceProvider, provider);
                var family = await database.Set<RefreshTokenFamily>().Include(value => value.Tokens)
                    .SingleAsync(value => value.UserId == user.Id);
                Assert.NotNull(family.RevokedAt);
                Assert.All(family.Tokens, token => Assert.NotNull(token.RevokedAt));
            }
        }
        finally
        {
            using var scope = factory.Services.CreateScope();
            var database = GetDatabase(scope.ServiceProvider, provider);
            var familyIds = await database.Set<RefreshTokenFamily>().Where(value => value.UserId == user.Id)
                .Select(value => value.Id).ToArrayAsync();
            await database.Set<RefreshToken>().Where(value => familyIds.Contains(value.FamilyId))
                .ExecuteUpdateAsync(setters => setters.SetProperty(value => value.ReplacedByTokenId, (Guid?)null));
            await database.Set<RefreshToken>().Where(value => familyIds.Contains(value.FamilyId)).ExecuteDeleteAsync();
            await database.Set<RefreshTokenFamily>().Where(value => value.UserId == user.Id).ExecuteDeleteAsync();
            await database.Set<User>().Where(value => value.Id == user.Id).ExecuteDeleteAsync();
        }
    }

    [Theory]
    [InlineData(PersistenceProvider.SqlServer)]
    [InlineData(PersistenceProvider.PostgreSql)]
    public async Task Parallel_basket_mutations_apply_one_revision(PersistenceProvider provider)
    {
        Assert.NotNull(fixture);
        using var factory = new ProviderContractWebApplicationFactory(provider);
        var now = DateTimeOffset.UtcNow;
        var table = new DiningTable
        {
            Label = $"Provider revision {Guid.NewGuid():N}",
            QrTokenHash = TokenHash(),
            CreatedAt = now
        };
        var account = new TableAccount { DiningTable = table, Status = TableAccountStatus.Open, OpenedAt = now };
        var session = new TableOrderSession
        {
            DiningTable = table,
            TableAccount = account,
            Revision = 1,
            CreatedAt = now
        };
        var participant = new TableOrderParticipant
        {
            Session = session,
            Name = "Revision participant",
            TokenHash = TokenHash(),
            JoinedAt = now
        };
        try
        {
            using (var scope = factory.Services.CreateScope())
            {
                var database = GetDatabase(scope.ServiceProvider, provider);
                database.Set<TableOrderParticipant>().Add(participant);
                await database.SaveChangesAsync();
            }

            async Task<bool> MutateAsync(string observation)
            {
                using var scope = factory.Services.CreateScope();
                var repository = scope.ServiceProvider.GetRequiredService<ITableRepository>();
                try
                {
                    var result = await repository.MutateBasketWithRevisionAsync(new TableBasketMutation(
                        session.Id, participant.TokenHash, 1, TableBasketMutationKind.UpdateParticipantObservation,
                        DateTimeOffset.UtcNow, Observation: observation), CancellationToken.None);
                    Assert.Equal(Cardapio.Application.Persistence.PersistenceWriteResult.Applied, result.Result);
                    return true;
                }
                catch (TablePersistenceException error) when (error.Failure == TablePersistenceFailure.StaleRevision)
                {
                    return false;
                }
            }

            var results = await Task.WhenAll(MutateAsync("first"), MutateAsync("second"));
            Assert.Single(results, value => value);
            Assert.Single(results, value => !value);

            using var verification = factory.Services.CreateScope();
            var databaseForCheck = GetDatabase(verification.ServiceProvider, provider);
            Assert.Equal(2, (await databaseForCheck.Set<TableOrderSession>()
                .SingleAsync(value => value.Id == session.Id)).Revision);
            Assert.Contains((await databaseForCheck.Set<TableOrderParticipant>()
                .SingleAsync(value => value.Id == participant.Id)).Observation,
                new[] { "first", "second" });
        }
        finally
        {
            using var scope = factory.Services.CreateScope();
            var database = GetDatabase(scope.ServiceProvider, provider);
            await database.Set<TableOrderParticipant>().Where(value => value.Id == participant.Id).ExecuteDeleteAsync();
            await database.Set<TableOrderSession>().Where(value => value.Id == session.Id).ExecuteDeleteAsync();
            await database.Set<TableAccount>().Where(value => value.Id == account.Id).ExecuteDeleteAsync();
            await database.Set<DiningTable>().Where(value => value.Id == table.Id).ExecuteDeleteAsync();
        }
    }

    [Theory]
    [InlineData(PersistenceProvider.SqlServer)]
    [InlineData(PersistenceProvider.PostgreSql)]
    public async Task Conditional_order_status_and_account_visibility_match(PersistenceProvider provider)
    {
        Assert.NotNull(fixture);
        using var factory = new ProviderContractWebApplicationFactory(provider);
        var data = await CreateBatchAsync(factory, provider);
        try
        {
            Guid orderId;
            using (var scope = factory.Services.CreateScope())
            {
                var database = GetDatabase(scope.ServiceProvider, provider);
                orderId = await database.Set<Order>().Where(value => value.TableAccountId == data.AccountId)
                    .OrderBy(value => value.Id).Select(value => value.Id).FirstAsync();
                var tables = scope.ServiceProvider.GetRequiredService<ITableRepository>();
                var before = await tables.GetWaiterAccountAsync(data.TableId, CancellationToken.None);
                Assert.Equal(500, before!.TotalCents);
                Assert.Empty(before.Orders);
            }

            using (var scope = factory.Services.CreateScope())
            {
                var orders = scope.ServiceProvider.GetRequiredService<IOrderRepository>();
                var first = await orders.ChangeStatusIfCurrentAsync(orderId, OrderStatus.PendingWaitress,
                    OrderStatus.Cancelled, Guid.Empty, UserRole.Owner, DateTimeOffset.UtcNow, CancellationToken.None);
                var stale = await orders.ChangeStatusIfCurrentAsync(orderId, OrderStatus.PendingWaitress,
                    OrderStatus.Cancelled, Guid.Empty, UserRole.Owner, DateTimeOffset.UtcNow, CancellationToken.None);
                Assert.Equal(Cardapio.Application.Persistence.PersistenceWriteResult.Applied, first.Result);
                Assert.Equal(Cardapio.Application.Persistence.PersistenceWriteResult.Conflict, stale.Result);
            }

            using (var scope = factory.Services.CreateScope())
            {
                var database = GetDatabase(scope.ServiceProvider, provider);
                var remainingId = await database.Set<Order>().Where(value => value.TableAccountId == data.AccountId
                    && value.Id != orderId).Select(value => value.Id).SingleAsync();
                await database.Set<Order>().Where(value => value.Id == remainingId).ExecuteUpdateAsync(setters => setters
                    .SetProperty(value => value.Status, OrderStatus.SentToKitchen)
                    .SetProperty(value => value.ApprovedByRole, UserRole.Waiter));
                var account = await scope.ServiceProvider.GetRequiredService<ITableRepository>()
                    .GetWaiterAccountAsync(data.TableId, CancellationToken.None);
                Assert.NotNull(account);
                Assert.Equal(300, account.TotalCents);
                Assert.Equal(remainingId, Assert.Single(account.Orders).Id);
            }
        }
        finally
        {
            await DeleteBatchAsync(factory, provider, data);
        }
    }

    [Theory]
    [InlineData(PersistenceProvider.SqlServer)]
    [InlineData(PersistenceProvider.PostgreSql)]
    public async Task Forced_second_batch_update_rolls_back_both_orders(PersistenceProvider provider)
    {
        Assert.NotNull(fixture);
        using var factory = new ProviderContractWebApplicationFactory(provider);
        var data = await CreateBatchAsync(factory, provider);
        try
        {
            await InstallFailureTriggerAsync(factory, provider);
            using var scope = factory.Services.CreateScope();
            var repository = scope.ServiceProvider.GetRequiredService<ITableRepository>();
            var error = await Record.ExceptionAsync(() => repository.ExecuteTableOrderBatchAsync(
                data.TableId, TableOrderBatchAction.Cancel, null, null, DateTimeOffset.UtcNow, CancellationToken.None));
            Assert.True(error is SqlException or PostgresException);

            using var verification = factory.Services.CreateScope();
            var database = GetDatabase(verification.ServiceProvider, provider);
            var orders = await database.Set<Order>().Where(value => value.TableAccountId == data.AccountId).ToArrayAsync();
            Assert.Equal(2, orders.Length);
            Assert.All(orders, order =>
            {
                Assert.Equal(OrderStatus.PendingWaitress, order.Status);
                Assert.Null(order.CancelledAt);
            });
        }
        finally
        {
            await DropFailureTriggerAsync(factory, provider);
            await DeleteBatchAsync(factory, provider, data);
        }
    }

    [Theory]
    [InlineData(PersistenceProvider.SqlServer)]
    [InlineData(PersistenceProvider.PostgreSql)]
    public async Task Parallel_batches_apply_each_order_once(PersistenceProvider provider)
    {
        Assert.NotNull(fixture);
        using var factory = new ProviderContractWebApplicationFactory(provider);
        var data = await CreateBatchAsync(factory, provider);
        try
        {
            async Task<int> CancelAsync()
            {
                using var scope = factory.Services.CreateScope();
                var repository = scope.ServiceProvider.GetRequiredService<ITableRepository>();
                var result = await repository.ExecuteTableOrderBatchAsync(data.TableId,
                    TableOrderBatchAction.Cancel, null, null, DateTimeOffset.UtcNow, CancellationToken.None);
                return result.Value!.AffectedCount;
            }

            var counts = await Task.WhenAll(CancelAsync(), CancelAsync());
            Assert.Equal(new[] { 0, 2 }, counts.Order());

            using var verification = factory.Services.CreateScope();
            var database = GetDatabase(verification.ServiceProvider, provider);
            var orders = await database.Set<Order>().Where(value => value.TableAccountId == data.AccountId).ToArrayAsync();
            Assert.Equal(2, orders.Length);
            Assert.All(orders, order =>
            {
                Assert.Equal(OrderStatus.Cancelled, order.Status);
                Assert.NotNull(order.CancelledAt);
            });
        }
        finally
        {
            await DeleteBatchAsync(factory, provider, data);
        }
    }

    private static async Task<BatchData> CreateBatchAsync(ProviderContractWebApplicationFactory factory,
        PersistenceProvider provider)
    {
        using var scope = factory.Services.CreateScope();
        var database = GetDatabase(scope.ServiceProvider, provider);
        var now = DateTimeOffset.UtcNow;
        var table = new DiningTable
        {
            Label = $"Provider batch {Guid.NewGuid():N}",
            QrTokenHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Guid.NewGuid().ToByteArray())),
            CreatedAt = now
        };
        var account = new TableAccount { DiningTable = table, Status = TableAccountStatus.Open, OpenedAt = now };
        var session = new TableOrderSession { DiningTable = table, TableAccount = account, CreatedAt = now };
        foreach (var _ in Enumerable.Range(0, 2))
        {
            account.Orders.Add(new Order
            {
                CustomerName = "Provider batch",
                DiningTable = table,
                TableAccount = account,
                Session = session,
                Status = OrderStatus.PendingWaitress,
                SubtotalCents = 200,
                TotalCents = 200,
                CreatedAt = now
            });
        }
        database.Set<TableAccount>().Add(account);
        await database.SaveChangesAsync();
        var secondId = await database.Set<Order>().Where(value => value.TableAccountId == account.Id)
            .OrderBy(value => value.Id).Skip(1).Select(value => value.Id).SingleAsync();
        await database.Set<Order>().Where(value => value.Id == secondId).ExecuteUpdateAsync(setters => setters
            .SetProperty(value => value.SubtotalCents, 300).SetProperty(value => value.TotalCents, 300));
        return new BatchData(table.Id, account.Id, session.Id);
    }

    private static async Task DeleteBatchAsync(ProviderContractWebApplicationFactory factory,
        PersistenceProvider provider, BatchData data)
    {
        using var scope = factory.Services.CreateScope();
        var database = GetDatabase(scope.ServiceProvider, provider);
        await database.Set<Order>().Where(value => value.TableAccountId == data.AccountId).ExecuteDeleteAsync();
        await database.Set<TableOrderSession>().Where(value => value.Id == data.SessionId).ExecuteDeleteAsync();
        await database.Set<TableAccount>().Where(value => value.Id == data.AccountId).ExecuteDeleteAsync();
        await database.Set<DiningTable>().Where(value => value.Id == data.TableId).ExecuteDeleteAsync();
    }

    private static async Task InstallFailureTriggerAsync(ProviderContractWebApplicationFactory factory,
        PersistenceProvider provider)
    {
        using var scope = factory.Services.CreateScope();
        var database = GetDatabase(scope.ServiceProvider, provider);
        if (provider == PersistenceProvider.SqlServer)
        {
            await database.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER [TR_ProviderBatchFail] ON [Orders] AFTER UPDATE AS
                BEGIN
                  IF EXISTS (SELECT 1 FROM inserted WHERE [Status] = N'CANCELLED' AND [TotalCents] = 300)
                    THROW 51000, 'Injected batch failure', 1;
                END
                """);
        }
        else
        {
            await database.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION "FN_ProviderBatchFail"() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  IF NEW."Status" = 'CANCELLED' AND NEW."TotalCents" = 300 THEN
                    RAISE EXCEPTION 'Injected batch failure';
                  END IF;
                  RETURN NEW;
                END;
                $$;
                """);
            await database.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER "TR_ProviderBatchFail" BEFORE UPDATE ON "Orders"
                FOR EACH ROW EXECUTE FUNCTION "FN_ProviderBatchFail"();
                """);
        }
    }

    private static async Task DropFailureTriggerAsync(ProviderContractWebApplicationFactory factory,
        PersistenceProvider provider)
    {
        using var scope = factory.Services.CreateScope();
        var database = GetDatabase(scope.ServiceProvider, provider);
        if (provider == PersistenceProvider.SqlServer)
        {
            await database.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS [TR_ProviderBatchFail]");
        }
        else
        {
            await database.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS \"TR_ProviderBatchFail\" ON \"Orders\"");
            await database.Database.ExecuteSqlRawAsync("DROP FUNCTION IF EXISTS \"FN_ProviderBatchFail\"()");
        }
    }

    private static DbContext GetDatabase(IServiceProvider services, PersistenceProvider provider) =>
        provider == PersistenceProvider.SqlServer
            ? services.GetRequiredService<CardapioDbContext>()
            : services.GetRequiredService<PostgreSqlDbContext>();

    private static string TokenHash() => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        Guid.NewGuid().ToByteArray()));

    private sealed record BatchData(Guid TableId, Guid AccountId, Guid SessionId);
}
