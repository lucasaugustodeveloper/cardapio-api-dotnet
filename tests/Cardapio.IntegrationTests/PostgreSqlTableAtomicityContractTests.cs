using Cardapio.Application.Tables;
using Cardapio.Domain;
using Cardapio.Infrastructure.PostgreSql.Tables;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace Cardapio.IntegrationTests;

[Collection("PostgreSQL integration")]
public sealed class PostgreSqlTableAtomicityContractTests(PostgreSqlIdentityDatabaseFixture fixture)
    : IClassFixture<PostgreSqlIdentityDatabaseFixture>
{
    [Fact]
    public async Task Basket_submission_creates_snapshot_and_clears_only_its_basket()
    {
        var data = await CreateBasketAsync();
        try
        {
            await using (var database = fixture.CreateContext())
            {
                ITableRepository repository = new PostgreSqlTableRepository(database);
                var result = await repository.SubmitBasketAsOrderAsync(new TableOrderSubmission(data.SessionId,
                    data.ParticipantHash, TokenHash(), DateTimeOffset.UtcNow), CancellationToken.None);
                Assert.Equal(TableOrderSubmissionStatus.Applied, result.Status);
                Assert.Equal(2468, result.Order?.TotalCents);
                var item = Assert.Single(result.Order!.Items);
                Assert.Equal("Original product", item.ProductName);
                Assert.Equal(1234, item.UnitPriceCents);
                Assert.Equal(2468, item.LineTotalCents);
            }

            await using (var database = fixture.CreateContext())
            {
                Assert.False(await database.TableOrderItems.AnyAsync(value => value.ParticipantId == data.ParticipantId));
                Assert.Equal(2, (await database.TableOrderSessions.SingleAsync(value => value.Id == data.SessionId)).Revision);
                Assert.Equal(1, await database.Orders.CountAsync(value => value.SessionId == data.SessionId));
            }
        }
        finally
        {
            await DeleteBasketDataAsync(data);
        }
    }

    [Fact]
    public async Task Forced_order_insert_failure_rolls_back_basket_and_revision()
    {
        var data = await CreateBasketAsync();
        try
        {
            await using (var database = fixture.CreateContext())
            {
                await database.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS \"TR_PG_FailOrderInsert\" ON \"Orders\"");
                await database.Database.ExecuteSqlRawAsync("DROP FUNCTION IF EXISTS \"FN_PG_FailOrderInsert\"()");
                await database.Database.ExecuteSqlRawAsync("""
                    CREATE FUNCTION "FN_PG_FailOrderInsert"() RETURNS trigger LANGUAGE plpgsql AS $$
                    BEGIN
                      RAISE EXCEPTION 'Injected test failure';
                    END;
                    $$;
                    """);
                await database.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER "TR_PG_FailOrderInsert" BEFORE INSERT ON "Orders"
                    FOR EACH ROW EXECUTE FUNCTION "FN_PG_FailOrderInsert"();
                    """);
            }

            await using (var database = fixture.CreateContext())
            {
                ITableRepository repository = new PostgreSqlTableRepository(database);
                await Assert.ThrowsAsync<DbUpdateException>(() => repository.SubmitBasketAsOrderAsync(
                    new TableOrderSubmission(data.SessionId, data.ParticipantHash, TokenHash(), DateTimeOffset.UtcNow),
                    CancellationToken.None));
            }

            await using (var database = fixture.CreateContext())
            {
                Assert.Equal(1, await database.TableOrderItems.CountAsync(value => value.ParticipantId == data.ParticipantId));
                Assert.Equal(1, (await database.TableOrderSessions.SingleAsync(value => value.Id == data.SessionId)).Revision);
                Assert.False(await database.Orders.AnyAsync(value => value.SessionId == data.SessionId));
            }
        }
        finally
        {
            await using (var database = fixture.CreateContext())
            {
                await database.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS \"TR_PG_FailOrderInsert\" ON \"Orders\"");
                await database.Database.ExecuteSqlRawAsync("DROP FUNCTION IF EXISTS \"FN_PG_FailOrderInsert\"()");
            }
            await DeleteBasketDataAsync(data);
        }
    }

    [Fact]
    public async Task Forced_second_batch_update_rolls_back_first_order_change()
    {
        var data = await CreateBasketAsync();
        try
        {
            await CreateTwoPendingOrdersAsync(data);
            await using (var database = fixture.CreateContext())
            {
                var secondId = await database.Orders.Where(value => value.SessionId == data.SessionId)
                    .OrderBy(value => value.Id).Skip(1).Select(value => value.Id).SingleAsync();
                await database.Orders.Where(value => value.Id == secondId).ExecuteUpdateAsync(setters => setters
                    .SetProperty(value => value.SubtotalCents, 300)
                    .SetProperty(value => value.TotalCents, 300));
                await database.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS \"TR_PG_FailBatchUpdate\" ON \"Orders\"");
                await database.Database.ExecuteSqlRawAsync("DROP FUNCTION IF EXISTS \"FN_PG_FailBatchUpdate\"()");
                await database.Database.ExecuteSqlRawAsync("""
                    CREATE FUNCTION "FN_PG_FailBatchUpdate"() RETURNS trigger LANGUAGE plpgsql AS $$
                    BEGIN
                      IF NEW."Status" = 'CANCELLED' AND NEW."TotalCents" = 300 THEN
                        RAISE EXCEPTION 'Injected batch failure';
                      END IF;
                      RETURN NEW;
                    END;
                    $$;
                    """);
                await database.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER "TR_PG_FailBatchUpdate" BEFORE UPDATE ON "Orders"
                    FOR EACH ROW EXECUTE FUNCTION "FN_PG_FailBatchUpdate"();
                    """);
            }

            await using (var database = fixture.CreateContext())
            {
                ITableRepository repository = new PostgreSqlTableRepository(database);
                await Assert.ThrowsAsync<PostgresException>(() => repository.ExecuteTableOrderBatchAsync(
                    data.TableId, TableOrderBatchAction.Cancel, null, null, DateTimeOffset.UtcNow,
                    CancellationToken.None));
            }

            await using (var database = fixture.CreateContext())
            {
                var orders = await database.Orders.Where(value => value.SessionId == data.SessionId).ToArrayAsync();
                Assert.Equal(2, orders.Length);
                Assert.All(orders, order =>
                {
                    Assert.Equal(OrderStatus.PendingWaitress, order.Status);
                    Assert.Null(order.CancelledAt);
                });
            }
        }
        finally
        {
            await using (var database = fixture.CreateContext())
            {
                await database.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS \"TR_PG_FailBatchUpdate\" ON \"Orders\"");
                await database.Database.ExecuteSqlRawAsync("DROP FUNCTION IF EXISTS \"FN_PG_FailBatchUpdate\"()");
            }
            await DeleteBasketDataAsync(data);
        }
    }

    [Fact]
    public async Task Concurrent_batches_apply_each_order_once_without_partial_updates()
    {
        var data = await CreateBasketAsync();
        try
        {
            await CreateTwoPendingOrdersAsync(data);

            async Task<int> CancelAsync()
            {
                await using var database = fixture.CreateContext();
                ITableRepository repository = new PostgreSqlTableRepository(database);
                var result = await repository.ExecuteTableOrderBatchAsync(data.TableId,
                    TableOrderBatchAction.Cancel, null, null, DateTimeOffset.UtcNow, CancellationToken.None);
                return result.Value!.AffectedCount;
            }

            var counts = await Task.WhenAll(CancelAsync(), CancelAsync());
            Assert.Equal(new[] { 0, 2 }, counts.Order());

            await using var database = fixture.CreateContext();
            var orders = await database.Orders.Where(value => value.SessionId == data.SessionId).ToArrayAsync();
            Assert.Equal(2, orders.Length);
            Assert.All(orders, order =>
            {
                Assert.Equal(OrderStatus.Cancelled, order.Status);
                Assert.NotNull(order.CancelledAt);
            });
        }
        finally
        {
            await DeleteBasketDataAsync(data);
        }
    }

    [Fact]
    public async Task Concurrent_account_closes_freeze_total_once_without_partial_session_state()
    {
        var data = await CreateBasketAsync();
        var user = new User
        {
            Name = "Account closer",
            Email = $"postgres-closer-{Guid.NewGuid():N}@example.com",
            PasswordHash = "test-only-hash",
            Role = UserRole.Waiter,
            CreatedAt = DateTimeOffset.UtcNow
        };
        try
        {
            await fixture.InsertUserAsync(user);
            await CreateTwoPendingOrdersAsync(data);
            await using (var database = fixture.CreateContext())
            {
                await database.TableOrderItems.Where(value => value.ParticipantId == data.ParticipantId).ExecuteDeleteAsync();
                await database.TableAccounts.Where(value => value.Id == data.AccountId).ExecuteUpdateAsync(setters =>
                    setters.SetProperty(value => value.Status, TableAccountStatus.CloseRequested)
                        .SetProperty(value => value.CloseRequestedAt, DateTimeOffset.UtcNow));
            }

            async Task<AccountCloseStatus?> CloseAsync()
            {
                await using var database = fixture.CreateContext();
                ITableRepository repository = new PostgreSqlTableRepository(database);
                try
                {
                    return (await repository.CloseAccountAsync(data.TableId, user.Id,
                        DateTimeOffset.UtcNow, CancellationToken.None)).Status;
                }
                catch (TablePersistenceException error) when (error.Failure == TablePersistenceFailure.NoActiveAccount)
                {
                    return null;
                }
            }

            var results = await Task.WhenAll(CloseAsync(), CloseAsync());
            Assert.Single(results, result => result == AccountCloseStatus.Applied);
            Assert.Single(results, result => result is null or AccountCloseStatus.Conflict);

            await using var verification = fixture.CreateContext();
            var account = await verification.TableAccounts.SingleAsync(value => value.Id == data.AccountId);
            var session = await verification.TableOrderSessions.SingleAsync(value => value.Id == data.SessionId);
            Assert.Equal(TableAccountStatus.Closed, account.Status);
            Assert.Equal(400, account.FinalTotalCents);
            Assert.Equal(user.Id, account.ClosedByUserId);
            Assert.False(session.IsActive);
            Assert.NotNull(session.EndedAt);
        }
        finally
        {
            await DeleteBasketDataAsync(data);
            await fixture.DeleteUserAsync(user.Id);
        }
    }

    [Fact]
    public async Task Concurrent_submissions_create_one_order_and_clear_basket_once()
    {
        var data = await CreateBasketAsync();
        try
        {
            async Task<bool> SubmitAsync()
            {
                await using var database = fixture.CreateContext();
                ITableRepository repository = new PostgreSqlTableRepository(database);
                try
                {
                    var result = await repository.SubmitBasketAsOrderAsync(new TableOrderSubmission(data.SessionId,
                        data.ParticipantHash, TokenHash(), DateTimeOffset.UtcNow), CancellationToken.None);
                    Assert.Equal(TableOrderSubmissionStatus.Applied, result.Status);
                    return true;
                }
                catch (TablePersistenceException error) when (error.Failure == TablePersistenceFailure.BasketEmpty)
                {
                    return false;
                }
            }

            var results = await Task.WhenAll(SubmitAsync(), SubmitAsync());
            Assert.Single(results, value => value);
            Assert.Single(results, value => !value);

            await using var verification = fixture.CreateContext();
            Assert.Equal(1, await verification.Orders.CountAsync(value => value.SessionId == data.SessionId));
            Assert.False(await verification.TableOrderItems.AnyAsync(value => value.ParticipantId == data.ParticipantId));
            Assert.Equal(2, (await verification.TableOrderSessions.SingleAsync(value => value.Id == data.SessionId)).Revision);
        }
        finally
        {
            await DeleteBasketDataAsync(data);
        }
    }

    [Fact]
    public async Task Close_request_racing_with_submission_keeps_consistent_account_and_basket()
    {
        var data = await CreateBasketAsync();
        try
        {
            async Task<TableOrderSubmissionStatus> SubmitAsync()
            {
                await using var database = fixture.CreateContext();
                ITableRepository repository = new PostgreSqlTableRepository(database);
                return (await repository.SubmitBasketAsOrderAsync(new TableOrderSubmission(data.SessionId,
                    data.ParticipantHash, TokenHash(), DateTimeOffset.UtcNow), CancellationToken.None)).Status;
            }

            async Task<bool> RequestCloseAsync()
            {
                await using var database = fixture.CreateContext();
                ITableRepository repository = new PostgreSqlTableRepository(database);
                try
                {
                    var result = await repository.RequestAccountCloseAsync(data.SessionId, data.ParticipantHash,
                        DateTimeOffset.UtcNow, CancellationToken.None);
                    return result.Result == Cardapio.Application.Persistence.PersistenceWriteResult.Applied;
                }
                catch (TablePersistenceException error) when (error.Failure == TablePersistenceFailure.ActiveBasketsNotEmpty)
                {
                    return false;
                }
            }

            var submission = SubmitAsync();
            var closeRequest = RequestCloseAsync();
            Assert.Equal(TableOrderSubmissionStatus.Applied, await submission);
            var closeApplied = await closeRequest;

            await using var verification = fixture.CreateContext();
            var account = await verification.TableAccounts.SingleAsync(value => value.Id == data.AccountId);
            Assert.Equal(closeApplied ? TableAccountStatus.CloseRequested : TableAccountStatus.Open, account.Status);
            Assert.Equal(1, await verification.Orders.CountAsync(value => value.SessionId == data.SessionId));
            Assert.False(await verification.TableOrderItems.AnyAsync(value => value.ParticipantId == data.ParticipantId));
            Assert.Equal(2, (await verification.TableOrderSessions.SingleAsync(value => value.Id == data.SessionId)).Revision);
        }
        finally
        {
            await DeleteBasketDataAsync(data);
        }
    }

    private async Task CreateTwoPendingOrdersAsync(BasketData data)
    {
        await using var database = fixture.CreateContext();
        foreach (var _ in Enumerable.Range(0, 2))
        {
            database.Orders.Add(new Order
            {
                CustomerName = "Batch contract",
                DiningTableId = data.TableId,
                TableAccountId = data.AccountId,
                SessionId = data.SessionId,
                ParticipantId = data.ParticipantId,
                Status = OrderStatus.PendingWaitress,
                SubtotalCents = 200,
                TotalCents = 200,
                CreatedAt = DateTimeOffset.UtcNow
            });
        }
        await database.SaveChangesAsync();
    }

    private async Task<BasketData> CreateBasketAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var table = new DiningTable { Label = $"Atomicity {Guid.NewGuid():N}", QrTokenHash = TokenHash(), CreatedAt = now };
        var account = new TableAccount { DiningTable = table, Status = TableAccountStatus.Open, OpenedAt = now };
        var session = new TableOrderSession
        {
            DiningTable = table,
            TableAccount = account,
            IsActive = true,
            Revision = 1,
            CreatedAt = now
        };
        var participantHash = TokenHash();
        var participant = new TableOrderParticipant
        {
            Session = session,
            Name = "Alice",
            TokenHash = participantHash,
            IsActive = true,
            JoinedAt = now
        };
        var category = new Category { Name = $"Atomicity {Guid.NewGuid():N}", CreatedAt = now };
        var product = new Product
        {
            Category = category,
            Name = "Original product",
            PriceCents = 1234,
            Available = true,
            CreatedAt = now
        };
        var basketItem = new TableOrderItem
        {
            Participant = participant,
            Product = product,
            Quantity = 2,
            UpdatedAt = now
        };
        await using var database = fixture.CreateContext();
        database.TableOrderItems.Add(basketItem);
        await database.SaveChangesAsync();
        return new BasketData(table.Id, account.Id, session.Id, participant.Id, category.Id, participantHash);
    }

    private async Task DeleteBasketDataAsync(BasketData data)
    {
        await using var database = fixture.CreateContext();
        await database.OrderItems.Where(value => value.Order.SessionId == data.SessionId).ExecuteDeleteAsync();
        await database.Orders.Where(value => value.SessionId == data.SessionId).ExecuteDeleteAsync();
        await database.TableOrderItems.Where(value => value.ParticipantId == data.ParticipantId).ExecuteDeleteAsync();
        await database.TableOrderParticipants.Where(value => value.SessionId == data.SessionId).ExecuteDeleteAsync();
        await database.TableOrderSessions.Where(value => value.Id == data.SessionId).ExecuteDeleteAsync();
        await database.TableAccounts.Where(value => value.Id == data.AccountId).ExecuteDeleteAsync();
        await database.DiningTables.Where(value => value.Id == data.TableId).ExecuteDeleteAsync();
        await database.Products.Where(value => value.CategoryId == data.CategoryId).ExecuteDeleteAsync();
        await database.Categories.Where(value => value.Id == data.CategoryId).ExecuteDeleteAsync();
    }

    private static string TokenHash() => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        Guid.NewGuid().ToByteArray())).ToLowerInvariant();

    private sealed record BasketData(Guid TableId, Guid AccountId, Guid SessionId, Guid ParticipantId,
        Guid CategoryId, string ParticipantHash);
}
