using Cardapio.Application.Persistence;
using Cardapio.Application.Security;
using Cardapio.Application.Tables;
using Cardapio.Application.Time;
using Cardapio.Domain;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class TableApplicationServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Create_table_persists_only_qr_hash_and_returns_frontend_path()
    {
        var repository = new RecordingTableRepository();

        var created = await Service(repository).CreateAsync(new NewTable("  Mesa 1  "), default);

        Assert.Equal("Mesa 1", repository.CreatedLabel);
        Assert.Equal("hash:token-1", repository.CreatedHash);
        Assert.Equal(Now, repository.WriteTime);
        Assert.Equal("/mesa/token-1", created.MenuUrl);
    }

    [Fact]
    public async Task Join_persists_hashed_credentials_and_returns_participant_token()
    {
        var repository = new RecordingTableRepository();

        var joined = await Service(repository).JoinAsync(new TableSessionJoin("qr", "  Ana  "), default);

        Assert.Equal("hash:qr", repository.JoinQrHash);
        Assert.Equal("hash:token-1", repository.JoinParticipantHash);
        Assert.Equal("Ana", repository.JoinName);
        Assert.Equal("token-1", joined!.ParticipantToken);
        Assert.Equal(1, joined.Revision);
    }

    [Fact]
    public async Task Basket_write_passes_revision_hash_and_time_and_reports_stale_revision()
    {
        var repository = new RecordingTableRepository
        {
            MutationResult = new PersistenceWrite<TableBasketMutationResult>(PersistenceWriteResult.Conflict)
        };

        var error = await Assert.ThrowsAsync<TableOperationException>(() => Service(repository)
            .AddItemAsync(Guid.NewGuid(), "participant", 7, new AddTableItem(Guid.NewGuid(), 2, "sem sal"), default));

        Assert.Equal(409, error.StatusCode);
        Assert.Equal("hash:participant", repository.Mutation!.ParticipantTokenHash);
        Assert.Equal(7, repository.Mutation.ExpectedRevision);
        Assert.Equal(TableBasketMutationKind.AddOrUpdateItem, repository.Mutation.Kind);
        Assert.Equal(Now, repository.Mutation.ChangedAt);
    }

    [Fact]
    public async Task Submit_basket_passes_only_hashes_and_reveals_tracking_token_on_success()
    {
        var repository = new RecordingTableRepository();

        var order = await Service(repository).SubmitOrderAsync(Guid.NewGuid(), "participant", default);

        Assert.Equal("hash:participant", repository.Submission!.ParticipantTokenHash);
        Assert.Equal("hash:token-1", repository.Submission.TrackingTokenHash);
        Assert.Equal(Now, repository.Submission.SubmittedAt);
        Assert.Equal("token-1", order.TrackingToken);
    }

    [Fact]
    public async Task Batch_send_passes_action_actor_and_time_and_preserves_conflict()
    {
        var repository = new RecordingTableRepository
        {
            BatchResult = new PersistenceWrite<TableBatchResult>(PersistenceWriteResult.Conflict)
        };
        var userId = Guid.NewGuid();

        var error = await Assert.ThrowsAsync<TableOperationException>(() => Service(repository)
            .SendTableOrdersToKitchenAsync(Guid.NewGuid(), userId, "MANAGER", default));

        Assert.Equal(409, error.StatusCode);
        Assert.Equal(TableOrderBatchAction.SendToKitchen, repository.BatchAction);
        Assert.Equal(userId, repository.BatchUserId);
        Assert.Equal(UserRole.Manager, repository.BatchRole);
        Assert.Equal(Now, repository.WriteTime);
    }

    [Fact]
    public async Task Close_account_passes_actor_and_time_and_maps_total_overflow()
    {
        var repository = new RecordingTableRepository
        {
            CloseResult = new AccountCloseWrite(AccountCloseStatus.TotalOutOfRange)
        };
        var userId = Guid.NewGuid();

        var error = await Assert.ThrowsAsync<TableOperationException>(() => Service(repository)
            .CloseAccountAsync(Guid.NewGuid(), userId, default));

        Assert.Equal(422, error.StatusCode);
        Assert.Equal(userId, repository.CloseUserId);
        Assert.Equal(Now, repository.WriteTime);
    }

    private static TableService Service(RecordingTableRepository repository) =>
        new(repository, new FixedTokens(), new FixedClock());

    private sealed class FixedClock : IClock { public DateTimeOffset UtcNow => Now; }
    private sealed class FixedTokens : IOpaqueTokenService
    {
        public string Generate() => "token-1";
        public string Hash(string token) => $"hash:{token}";
        public bool Matches(string token, string? storedHash) => Hash(token) == storedHash;
    }

    private sealed class RecordingTableRepository : ITableRepository
    {
        public string? CreatedLabel { get; private set; }
        public string? CreatedHash { get; private set; }
        public DateTimeOffset? WriteTime { get; private set; }
        public string? JoinQrHash { get; private set; }
        public string? JoinParticipantHash { get; private set; }
        public string? JoinName { get; private set; }
        public TableBasketMutation? Mutation { get; private set; }
        public PersistenceWrite<TableBasketMutationResult>? MutationResult { get; init; }
        public TableOrderSubmission? Submission { get; private set; }
        public TableOrderBatchAction? BatchAction { get; private set; }
        public Guid? BatchUserId { get; private set; }
        public UserRole? BatchRole { get; private set; }
        public PersistenceWrite<TableBatchResult>? BatchResult { get; init; }
        public Guid? CloseUserId { get; private set; }
        public AccountCloseWrite? CloseResult { get; init; }

        public Task<string?> ResolveAsync(string hash, CancellationToken ct) => throw new NotImplementedException();
        public Task<IReadOnlyList<TableListItem>> ListAsync(TableFilters filters, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<PersistedTable> CreateAsync(NewTable table, string hash, DateTimeOffset now, CancellationToken ct)
        {
            CreatedLabel = table.Label;
            CreatedHash = hash;
            WriteTime = now;
            return Task.FromResult(new PersistedTable(Guid.NewGuid(), table.Label));
        }
        public Task<bool> DeactivateAsync(Guid id, DateTimeOffset now, CancellationToken ct) => throw new NotImplementedException();
        public Task<PersistedTable?> RotateQrTokenAsync(Guid id, string hash, DateTimeOffset now, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<bool> DeleteAsync(Guid id, DateTimeOffset now, CancellationToken ct) => throw new NotImplementedException();
        public Task<PersistenceWrite<PersistedTableJoin>> JoinParticipantAndOpenSessionAsync(
            string qrHash, string name, string participantHash, DateTimeOffset now, CancellationToken ct)
        {
            JoinQrHash = qrHash;
            JoinParticipantHash = participantHash;
            JoinName = name;
            WriteTime = now;
            return Task.FromResult(new PersistenceWrite<PersistedTableJoin>(PersistenceWriteResult.Applied,
                new PersistedTableJoin(Guid.NewGuid(), Guid.NewGuid(), 1)));
        }
        public Task<TableSessionView?> GetSessionAsync(Guid id, string hash, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<PersistenceWrite<TableBasketMutationResult>> MutateBasketWithRevisionAsync(
            TableBasketMutation mutation, CancellationToken ct)
        {
            Mutation = mutation;
            return Task.FromResult(MutationResult ?? new PersistenceWrite<TableBasketMutationResult>(
                PersistenceWriteResult.NotFound));
        }
        public Task<TableOrderSubmissionWrite> SubmitBasketAsOrderAsync(TableOrderSubmission submission, CancellationToken ct)
        {
            Submission = submission;
            return Task.FromResult(new TableOrderSubmissionWrite(TableOrderSubmissionStatus.Applied,
                new TableOrderView(Guid.NewGuid(), "Ana", "PENDING_WAITRESS", 250, 250, Now, [])));
        }
        public Task<TableOrdersView> GetTableOrdersAsync(Guid id, CancellationToken ct) => throw new NotImplementedException();
        public Task<PersistenceWrite<TableBatchResult>> ExecuteTableOrderBatchAsync(Guid id,
            TableOrderBatchAction action, Guid? userId, UserRole? role, DateTimeOffset at, CancellationToken ct)
        {
            BatchAction = action;
            BatchUserId = userId;
            BatchRole = role;
            WriteTime = at;
            return Task.FromResult(BatchResult ?? new PersistenceWrite<TableBatchResult>(PersistenceWriteResult.Applied,
                new TableBatchResult(0)));
        }
        public Task<TableAccountView?> GetParticipantAccountAsync(Guid id, string hash, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<PersistenceWrite<TableAccountView>> RequestAccountCloseAsync(Guid id, string hash,
            DateTimeOffset at, CancellationToken ct) => throw new NotImplementedException();
        public Task<IReadOnlyList<TableAccountCloseRequestView>> GetAccountCloseRequestsAsync(CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<TableAccountView?> GetWaiterAccountAsync(Guid id, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<AccountCloseWrite> CloseAccountAsync(Guid id, Guid userId, DateTimeOffset at, CancellationToken ct)
        {
            CloseUserId = userId;
            WriteTime = at;
            return Task.FromResult(CloseResult ?? new AccountCloseWrite(AccountCloseStatus.NotFound));
        }
    }
}
