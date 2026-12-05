using Cardapio.Application.Persistence;
using Cardapio.Application.Tables;
using Cardapio.Infrastructure.PostgreSql.Tables;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Cardapio.IntegrationTests;

[Collection("PostgreSQL integration")]
public sealed class PostgreSqlTableRepositoryContractTests(PostgreSqlIdentityDatabaseFixture fixture)
    : IClassFixture<PostgreSqlIdentityDatabaseFixture>
{
    [Fact]
    public async Task Concurrent_joins_share_one_account_and_session()
    {
        var (tableId, qrHash) = await CreateTableAsync();
        try
        {
            async Task<PersistenceWrite<PersistedTableJoin>> JoinAsync(string name)
            {
                await using var database = fixture.CreateContext();
                ITableRepository repository = new PostgreSqlTableRepository(database);
                return await repository.JoinParticipantAndOpenSessionAsync(qrHash, name, TokenHash(),
                    DateTimeOffset.UtcNow, CancellationToken.None);
            }

            var joins = await Task.WhenAll(JoinAsync("Alice"), JoinAsync("Bob"));
            Assert.All(joins, join => Assert.Equal(PersistenceWriteResult.Applied, join.Result));
            Assert.Equal(joins[0].Value?.SessionId, joins[1].Value?.SessionId);
            Assert.NotEqual(joins[0].Value?.ParticipantId, joins[1].Value?.ParticipantId);

            await using var database = fixture.CreateContext();
            Assert.Equal(1, await database.TableAccounts.CountAsync(value => value.DiningTableId == tableId));
            var session = await database.TableOrderSessions.SingleAsync(value => value.DiningTableId == tableId);
            Assert.True(session.IsActive);
            Assert.Equal(2, session.Revision);
            Assert.Equal(2, await database.TableOrderParticipants.CountAsync(value => value.SessionId == session.Id));
        }
        finally
        {
            await DeleteTableDataAsync(tableId);
        }
    }

    [Fact]
    public async Task Stale_revision_does_not_apply_second_basket_mutation()
    {
        var (tableId, qrHash) = await CreateTableAsync();
        var participantHash = TokenHash();
        try
        {
            Guid sessionId;
            await using (var database = fixture.CreateContext())
            {
                ITableRepository repository = new PostgreSqlTableRepository(database);
                var join = await repository.JoinParticipantAndOpenSessionAsync(qrHash, "Alice", participantHash,
                    DateTimeOffset.UtcNow, CancellationToken.None);
                sessionId = join.Value!.SessionId;
                Assert.Equal(1, join.Value.Revision);
            }

            var first = new TableBasketMutation(sessionId, participantHash, 1,
                TableBasketMutationKind.UpdateParticipantObservation, DateTimeOffset.UtcNow,
                Observation: "first");
            var stale = first with { Observation = "stale" };
            await using (var database = fixture.CreateContext())
            {
                ITableRepository repository = new PostgreSqlTableRepository(database);
                Assert.Equal(PersistenceWriteResult.Applied,
                    (await repository.MutateBasketWithRevisionAsync(first, CancellationToken.None)).Result);
            }

            await using (var database = fixture.CreateContext())
            {
                ITableRepository repository = new PostgreSqlTableRepository(database);
                var error = await Assert.ThrowsAsync<TablePersistenceException>(() =>
                    repository.MutateBasketWithRevisionAsync(stale, CancellationToken.None));
                Assert.Equal(TablePersistenceFailure.StaleRevision, error.Failure);
            }

            await using (var database = fixture.CreateContext())
            {
                var session = await database.TableOrderSessions.SingleAsync(value => value.Id == sessionId);
                var participant = await database.TableOrderParticipants.SingleAsync(value => value.SessionId == sessionId);
                Assert.Equal(2, session.Revision);
                Assert.Equal("first", participant.Observation);
            }
        }
        finally
        {
            await DeleteTableDataAsync(tableId);
        }
    }

    [Fact]
    public async Task Concurrent_basket_mutations_apply_one_revision_and_one_observation()
    {
        var (tableId, qrHash) = await CreateTableAsync();
        var participantHash = TokenHash();
        try
        {
            Guid sessionId;
            await using (var database = fixture.CreateContext())
            {
                ITableRepository repository = new PostgreSqlTableRepository(database);
                sessionId = (await repository.JoinParticipantAndOpenSessionAsync(qrHash, "Alice", participantHash,
                    DateTimeOffset.UtcNow, CancellationToken.None)).Value!.SessionId;
            }

            async Task<bool> MutateAsync(string observation)
            {
                await using var database = fixture.CreateContext();
                ITableRepository repository = new PostgreSqlTableRepository(database);
                try
                {
                    var result = await repository.MutateBasketWithRevisionAsync(new TableBasketMutation(
                        sessionId, participantHash, 1, TableBasketMutationKind.UpdateParticipantObservation,
                        DateTimeOffset.UtcNow, Observation: observation), CancellationToken.None);
                    Assert.Equal(PersistenceWriteResult.Applied, result.Result);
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

            await using var verification = fixture.CreateContext();
            var session = await verification.TableOrderSessions.SingleAsync(value => value.Id == sessionId);
            var participant = await verification.TableOrderParticipants.SingleAsync(value => value.SessionId == sessionId);
            Assert.Equal(2, session.Revision);
            Assert.Contains(participant.Observation, new[] { "first", "second" });
        }
        finally
        {
            await DeleteTableDataAsync(tableId);
        }
    }

    private async Task<(Guid TableId, string QrHash)> CreateTableAsync()
    {
        var qrHash = TokenHash();
        await using var database = fixture.CreateContext();
        ITableRepository repository = new PostgreSqlTableRepository(database);
        var table = await repository.CreateAsync(new NewTable($"PostgreSQL {Guid.NewGuid():N}"), qrHash,
            DateTimeOffset.UtcNow, CancellationToken.None);
        return (table.Id, qrHash);
    }

    private async Task DeleteTableDataAsync(Guid tableId)
    {
        await using var database = fixture.CreateContext();
        var sessionIds = await database.TableOrderSessions.Where(value => value.DiningTableId == tableId)
            .Select(value => value.Id).ToArrayAsync();
        await database.TableOrderParticipants.Where(value => sessionIds.Contains(value.SessionId)).ExecuteDeleteAsync();
        await database.TableOrderSessions.Where(value => value.DiningTableId == tableId).ExecuteDeleteAsync();
        await database.TableAccounts.Where(value => value.DiningTableId == tableId).ExecuteDeleteAsync();
        await database.DiningTables.Where(value => value.Id == tableId).ExecuteDeleteAsync();
    }

    private static string TokenHash() => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        Guid.NewGuid().ToByteArray())).ToLowerInvariant();
}
