using Cardapio.Application.Orders;
using Cardapio.Application.Persistence;
using Cardapio.Application.Security;
using Cardapio.Application.Time;
using Cardapio.Domain;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class OrderApplicationServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Create_freezes_product_snapshots_and_emits_tracking_token_once()
    {
        var productId = Guid.NewGuid();
        var repository = new RecordingOrderRepository
        {
            Products = [new OrderProductSnapshot(productId, "Suco", 250, true, false)]
        };
        var service = CreateService(repository);

        var (view, token) = await service.CreateAsync(
            new NewOrder("  Cliente  ", [new NewOrderItem(productId, 2)]), default);

        Assert.Equal("issued-token", token);
        Assert.Equal("issued-token", view.TrackingToken);
        Assert.Equal("Cliente", repository.CreatedOrder!.CustomerName);
        Assert.Equal("hash:issued-token", repository.CreatedOrder.TrackingTokenHash);
        Assert.Equal(500, repository.CreatedOrder.TotalCents);
        var item = Assert.Single(repository.CreatedOrder.Items);
        Assert.Equal("Suco", item.ProductNameSnapshot);
        Assert.Equal(250, item.UnitPriceCents);
        Assert.Equal(500, item.LineTotalCents);
        Assert.Equal(Now, repository.CreatedOrder.CreatedAt);
    }

    [Fact]
    public async Task Create_rejects_unavailable_products_before_persisting()
    {
        var unavailableId = Guid.NewGuid();
        var missingId = Guid.NewGuid();
        var repository = new RecordingOrderRepository
        {
            Products = [new OrderProductSnapshot(unavailableId, "Suco", 250, false, false)]
        };

        var error = await Assert.ThrowsAsync<OrderOperationException>(() => CreateService(repository).CreateAsync(
            new NewOrder("Cliente", [new NewOrderItem(unavailableId, 1), new NewOrderItem(missingId, 1)]), default));

        Assert.Equal(400, error.StatusCode);
        Assert.Equal(new[] { unavailableId, missingId }.Order(), error.UnavailableProductIds);
        Assert.Null(repository.CreatedOrder);
    }

    [Fact]
    public async Task Create_translates_transactional_product_conflict_without_returning_token()
    {
        var productId = Guid.NewGuid();
        var repository = new RecordingOrderRepository
        {
            Products = [new OrderProductSnapshot(productId, "Suco", 250, true, false)],
            Creation = new OrderCreation(OrderCreationStatus.Conflict)
        };

        var error = await Assert.ThrowsAsync<OrderOperationException>(() => CreateService(repository).CreateAsync(
            new NewOrder("Cliente", [new NewOrderItem(productId, 1)]), default));

        Assert.Equal(409, error.StatusCode);
        Assert.NotNull(repository.CreatedOrder);
    }

    [Fact]
    public async Task Tracking_requires_hash_and_never_returns_token()
    {
        var repository = new RecordingOrderRepository
        {
            Tracking = new OrderTrackingView("PENDING_WAITRESS", Now, 250,
                [new OrderItemView("Suco", 250, 1, 250)])
        };

        var result = await CreateService(repository).GetTrackingAsync(Guid.NewGuid(), "secret", default);

        Assert.Equal("hash:secret", repository.TrackingHash);
        Assert.Equal(250, result!.TotalCents);
    }

    [Theory]
    [InlineData("WAITER", "SENT_TO_KITCHEN", true)]
    [InlineData("KITCHEN", "SENT_TO_KITCHEN", false)]
    [InlineData("OWNER", "PREPARING", false)]
    public async Task Status_change_checks_profile_and_current_state_before_write(string role, string target, bool allowed)
    {
        var orderId = Guid.NewGuid();
        var repository = new RecordingOrderRepository { ExistingOrder = View(orderId, "PENDING_WAITRESS") };

        if (allowed)
        {
            await CreateService(repository).ChangeStatusAsync(orderId, target, Guid.NewGuid(), role, default);
            Assert.Equal(OrderStatus.PendingWaitress, repository.ExpectedStatus);
            Assert.Equal(OrderStatus.SentToKitchen, repository.TargetStatus);
            Assert.Equal(Now, repository.ChangeTime);
        }
        else
        {
            var error = await Assert.ThrowsAsync<OrderOperationException>(() => CreateService(repository)
                .ChangeStatusAsync(orderId, target, Guid.NewGuid(), role, default));
            Assert.Equal(role == "KITCHEN" ? 403 : 409, error.StatusCode);
            Assert.Null(repository.ExpectedStatus);
        }
    }

    [Fact]
    public async Task Status_change_reports_concurrent_conflict()
    {
        var repository = new RecordingOrderRepository
        {
            ExistingOrder = View(Guid.NewGuid(), "PENDING_WAITRESS"),
            ChangeResult = new PersistenceWrite<OrderView>(PersistenceWriteResult.Conflict)
        };

        var error = await Assert.ThrowsAsync<OrderOperationException>(() => CreateService(repository)
            .ChangeStatusAsync(repository.ExistingOrder.Id, "SENT_TO_KITCHEN", Guid.NewGuid(), "WAITER", default));

        Assert.Equal("ORDER_STATE_CONFLICT", error.Code);
    }

    [Theory]
    [InlineData(false, null, 403)]
    [InlineData(true, null, 401)]
    public async Task Participant_cancellation_distinguishes_non_table_order_and_invalid_token(
        bool hasParticipant, Guid? matchedParticipantId, int expectedStatus)
    {
        var orderId = Guid.NewGuid();
        var repository = new RecordingOrderRepository
        {
            ExistingOrder = View(orderId, "PENDING_WAITRESS"),
            ParticipantLookup = new ParticipantOrderLookup(hasParticipant, matchedParticipantId)
        };

        var error = await Assert.ThrowsAsync<OrderOperationException>(() => CreateService(repository)
            .CancelByParticipantAsync(orderId, "secret", default));

        Assert.Equal(expectedStatus, error.StatusCode);
        Assert.Equal("hash:secret", repository.ParticipantHash);
        Assert.Null(repository.CancelledParticipantId);
    }

    [Fact]
    public async Task Participant_cancellation_uses_expected_state_and_reports_concurrent_change()
    {
        var orderId = Guid.NewGuid();
        var participantId = Guid.NewGuid();
        var repository = new RecordingOrderRepository
        {
            ExistingOrder = View(orderId, "SENT_TO_KITCHEN"),
            ParticipantLookup = new ParticipantOrderLookup(true, participantId),
            CancellationResult = new PersistenceWrite<OrderView>(PersistenceWriteResult.Conflict)
        };

        var error = await Assert.ThrowsAsync<OrderOperationException>(() => CreateService(repository)
            .CancelByParticipantAsync(orderId, "secret", default));

        Assert.Equal("ORDER_STATE_CONFLICT", error.Code);
        Assert.Equal(participantId, repository.CancelledParticipantId);
        Assert.Equal(OrderStatus.SentToKitchen, repository.ExpectedStatus);
        Assert.Equal(Now, repository.ChangeTime);
    }

    [Fact]
    public async Task Daily_summary_uses_sao_paulo_day_and_forwards_exclusive_end()
    {
        var repository = new RecordingOrderRepository();
        var now = new DateTimeOffset(2026, 12, 5, 2, 30, 0, TimeSpan.Zero);

        await CreateService(repository).GetSummaryAsync(null, null, now, default);

        Assert.Equal(new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.FromHours(-3)), repository.SummaryFrom);
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.FromHours(-3)), repository.SummaryTo);
    }

    private static OrderView View(Guid id, string status) => new(id, "Cliente", status, 250, 250, Now, []);
    private static OrderService CreateService(RecordingOrderRepository repository) =>
        new(repository, new FixedTokens(), new FixedClock());

    private sealed class FixedClock : IClock { public DateTimeOffset UtcNow => Now; }
    private sealed class FixedTokens : IOpaqueTokenService
    {
        public string Generate() => "issued-token";
        public string Hash(string token) => $"hash:{token}";
        public bool Matches(string token, string? storedHash) => Hash(token) == storedHash;
    }

    private sealed class RecordingOrderRepository : IOrderRepository
    {
        public IReadOnlyList<OrderProductSnapshot> Products { get; init; } = [];
        public OrderCreation? Creation { get; init; }
        public Order? CreatedOrder { get; private set; }
        public OrderTrackingView? Tracking { get; init; }
        public string? TrackingHash { get; private set; }
        public OrderView? ExistingOrder { get; init; }
        public ParticipantOrderLookup? ParticipantLookup { get; init; }
        public string? ParticipantHash { get; private set; }
        public PersistenceWrite<OrderView>? CancellationResult { get; init; }
        public Guid? CancelledParticipantId { get; private set; }
        public DateTimeOffset? SummaryFrom { get; private set; }
        public DateTimeOffset? SummaryTo { get; private set; }
        public PersistenceWrite<OrderView>? ChangeResult { get; init; }
        public OrderStatus? ExpectedStatus { get; private set; }
        public OrderStatus? TargetStatus { get; private set; }
        public DateTimeOffset? ChangeTime { get; private set; }

        public Task<OrderCreation> CreateOrderWithSnapshotsAsync(Order order, CancellationToken ct)
        {
            CreatedOrder = order;
            return Task.FromResult(Creation ?? new OrderCreation(OrderCreationStatus.Created,
                View(order.Id, "PENDING_WAITRESS")));
        }
        public Task<IReadOnlyList<OrderProductSnapshot>> GetOrderProductsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
            Task.FromResult(Products);
        public Task<OrderTrackingView?> GetTrackingAsync(Guid id, string hash, CancellationToken ct)
        {
            TrackingHash = hash;
            return Task.FromResult(Tracking);
        }
        public Task<ParticipantOrderLookup?> FindParticipantForOrderAsync(Guid id, string hash, CancellationToken ct)
        {
            ParticipantHash = hash;
            return Task.FromResult(ParticipantLookup);
        }
        public Task<OrderView?> GetAsync(Guid id, UserRole role, CancellationToken ct) => Task.FromResult(ExistingOrder);
        public Task<IReadOnlyList<OrderView>> ListAsync(UserRole role, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<OrderSummary> GetSummaryAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
        {
            SummaryFrom = from;
            SummaryTo = to;
            return Task.FromResult(new OrderSummary(from, to, 0, 0, 0, 0, null, null, null));
        }
        public Task<ApprovalsSummary> GetApprovalsSummaryAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<PersistenceWrite<OrderView>> ChangeStatusIfCurrentAsync(Guid id, OrderStatus expected,
            OrderStatus target, Guid userId, UserRole role, DateTimeOffset at, CancellationToken ct)
        {
            ExpectedStatus = expected;
            TargetStatus = target;
            ChangeTime = at;
            return Task.FromResult(ChangeResult ?? new PersistenceWrite<OrderView>(PersistenceWriteResult.Applied,
                View(id, target.ToString().ToUpperInvariant())));
        }
        public Task<PersistenceWrite<OrderView>> CancelParticipantOrderIfCurrentAsync(Guid id, Guid participantId,
            OrderStatus expected, DateTimeOffset at, CancellationToken ct)
        {
            CancelledParticipantId = participantId;
            ExpectedStatus = expected;
            ChangeTime = at;
            return Task.FromResult(CancellationResult ?? new PersistenceWrite<OrderView>(PersistenceWriteResult.Applied,
                View(id, "CANCELLED")));
        }
    }
}
