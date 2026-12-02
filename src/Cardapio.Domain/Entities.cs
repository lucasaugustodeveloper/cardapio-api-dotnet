namespace Cardapio.Domain;

public enum UserRole
{
    Owner,
    Manager,
    Waiter,
    Kitchen
}

public enum TableAccountStatus
{
    Open,
    CloseRequested,
    Closed
}

public enum OrderStatus
{
    PendingWaitress,
    SentToKitchen,
    Preparing,
    Ready,
    Delivered,
    Cancelled
}

public sealed class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public UserRole Role { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public ICollection<RefreshTokenFamily> RefreshTokenFamilies { get; } = new List<RefreshTokenFamily>();
}

public sealed class RefreshTokenFamily
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset AbsoluteExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public User User { get; set; } = null!;
    public ICollection<RefreshToken> Tokens { get; } = new List<RefreshToken>();
}

public sealed class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FamilyId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? ReplacedByTokenId { get; set; }
    public RefreshTokenFamily Family { get; set; } = null!;
    public RefreshToken? ReplacedByToken { get; set; }
}

public sealed class Category
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public ICollection<Product> Products { get; } = new List<Product>();
}

public sealed class Product
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CategoryId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int PriceCents { get; set; }
    public bool Available { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public Category Category { get; set; } = null!;
    public ICollection<TableOrderItem> TableOrderItems { get; } = new List<TableOrderItem>();
    public ICollection<OrderItem> OrderItems { get; } = new List<OrderItem>();
}

public sealed class DiningTable
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Label { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public string QrTokenHash { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public ICollection<TableAccount> Accounts { get; } = new List<TableAccount>();
}

public sealed class TableAccount
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DiningTableId { get; set; }
    public TableAccountStatus Status { get; set; }
    public DateTimeOffset OpenedAt { get; set; }
    public DateTimeOffset? CloseRequestedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public long? FinalTotalCents { get; set; }
    public Guid? ClosedByUserId { get; set; }
    public DiningTable DiningTable { get; set; } = null!;
    public User? ClosedByUser { get; set; }
    public ICollection<TableOrderSession> Sessions { get; } = new List<TableOrderSession>();
    public ICollection<Order> Orders { get; } = new List<Order>();
}

public sealed class TableOrderSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DiningTableId { get; set; }
    public Guid TableAccountId { get; set; }
    public bool IsActive { get; set; } = true;
    public int Revision { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public DiningTable DiningTable { get; set; } = null!;
    public TableAccount TableAccount { get; set; } = null!;
    public ICollection<TableOrderParticipant> Participants { get; } = new List<TableOrderParticipant>();
    public ICollection<Order> Orders { get; } = new List<Order>();
}

public sealed class TableOrderParticipant
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SessionId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Observation { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public DateTimeOffset JoinedAt { get; set; }
    public DateTimeOffset? LeftAt { get; set; }
    public TableOrderSession Session { get; set; } = null!;
    public ICollection<TableOrderItem> BasketItems { get; } = new List<TableOrderItem>();
    public ICollection<Order> Orders { get; } = new List<Order>();
}

public sealed class TableOrderItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ParticipantId { get; set; }
    public Guid ProductId { get; set; }
    public int Quantity { get; set; }
    public string? Observation { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public TableOrderParticipant Participant { get; set; } = null!;
    public Product Product { get; set; } = null!;
}

public sealed class Order
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string? CustomerName { get; set; }
    public Guid? DiningTableId { get; set; }
    public Guid? TableAccountId { get; set; }
    public Guid? SessionId { get; set; }
    public Guid? ParticipantId { get; set; }
    public OrderStatus Status { get; set; }
    public int SubtotalCents { get; set; }
    public int TotalCents { get; set; }
    public string? TrackingTokenHash { get; set; }
    public Guid? ApprovedByUserId { get; set; }
    public UserRole? ApprovedByRole { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public DateTimeOffset? PreparingAt { get; set; }
    public DateTimeOffset? ReadyAt { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public DiningTable? DiningTable { get; set; }
    public TableAccount? TableAccount { get; set; }
    public TableOrderSession? Session { get; set; }
    public TableOrderParticipant? Participant { get; set; }
    public User? ApprovedByUser { get; set; }
    public ICollection<OrderItem> Items { get; } = new List<OrderItem>();
}

public sealed class OrderItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public Guid? ProductId { get; set; }
    public Guid? ParticipantId { get; set; }
    public string ProductNameSnapshot { get; set; } = string.Empty;
    public int UnitPriceCents { get; set; }
    public int LineTotalCents { get; set; }
    public int Quantity { get; set; }
    public string? ParticipantNameSnapshot { get; set; }
    public string? Observation { get; set; }
    public Order Order { get; set; } = null!;
    public Product? Product { get; set; }
    public TableOrderParticipant? Participant { get; set; }
}
