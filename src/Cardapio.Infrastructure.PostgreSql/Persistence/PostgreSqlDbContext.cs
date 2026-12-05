using Cardapio.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Cardapio.Infrastructure.PostgreSql.Persistence;

public sealed class PostgreSqlDbContext(DbContextOptions<PostgreSqlDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<RefreshTokenFamily> RefreshTokenFamilies => Set<RefreshTokenFamily>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<DiningTable> DiningTables => Set<DiningTable>();
    public DbSet<TableAccount> TableAccounts => Set<TableAccount>();
    public DbSet<TableOrderSession> TableOrderSessions => Set<TableOrderSession>();
    public DbSet<TableOrderParticipant> TableOrderParticipants => Set<TableOrderParticipant>();
    public DbSet<TableOrderItem> TableOrderItems => Set<TableOrderItem>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ConfigureUsers(modelBuilder);
        ConfigureMenu(modelBuilder);
        ConfigureTables(modelBuilder);
        ConfigureOrders(modelBuilder);
    }

    private static void ConfigureUsers(ModelBuilder modelBuilder)
    {
        var user = modelBuilder.Entity<User>();
        user.ToTable("Users", table => table.HasCheckConstraint(
            "CK_Users_Role",
            "\"Role\" IN ('OWNER', 'MANAGER', 'WAITER', 'KITCHEN')"));
        user.HasKey(entity => entity.Id);
        user.Property(entity => entity.Name).HasMaxLength(120).IsRequired();
        user.Property(entity => entity.Email).HasMaxLength(254).IsRequired();
        user.Property(entity => entity.PasswordHash).HasMaxLength(255).IsRequired();
        user.Property(entity => entity.Role).HasConversion(RoleConverter).HasMaxLength(16).IsRequired();
        user.HasIndex(entity => entity.Email).IsUnique().HasDatabaseName("IX_Users_Email");

        var family = modelBuilder.Entity<RefreshTokenFamily>();
        family.ToTable("RefreshTokenFamilies");
        family.HasKey(entity => entity.Id);
        family.HasOne(entity => entity.User).WithMany(entity => entity.RefreshTokenFamilies)
            .HasForeignKey(entity => entity.UserId).OnDelete(DeleteBehavior.Restrict);
        family.HasIndex(entity => new { entity.UserId, entity.AbsoluteExpiresAt });

        var token = modelBuilder.Entity<RefreshToken>();
        token.ToTable("RefreshTokens");
        token.HasKey(entity => entity.Id);
        token.Property(entity => entity.TokenHash).HasMaxLength(64).IsFixedLength().IsRequired();
        token.HasOne(entity => entity.Family).WithMany(entity => entity.Tokens)
            .HasForeignKey(entity => entity.FamilyId).OnDelete(DeleteBehavior.Restrict);
        token.HasOne(entity => entity.ReplacedByToken).WithOne()
            .HasForeignKey<RefreshToken>(entity => entity.ReplacedByTokenId).OnDelete(DeleteBehavior.Restrict);
        token.HasIndex(entity => entity.TokenHash).IsUnique();
        token.HasIndex(entity => new { entity.FamilyId, entity.ExpiresAt });
    }

    private static void ConfigureMenu(ModelBuilder modelBuilder)
    {
        var category = modelBuilder.Entity<Category>();
        category.ToTable("Categories");
        category.HasKey(entity => entity.Id);
        category.Property(entity => entity.Name).HasMaxLength(100).IsRequired();
        category.HasIndex(entity => entity.Name);

        var product = modelBuilder.Entity<Product>();
        product.ToTable("Products", table => table.HasCheckConstraint(
            "CK_Product_PriceCents_Positive",
            "\"PriceCents\" > 0"));
        product.HasKey(entity => entity.Id);
        product.Property(entity => entity.Name).HasMaxLength(120).IsRequired();
        product.Property(entity => entity.Description).HasMaxLength(500);
        product.Property(entity => entity.PriceCents).HasColumnType("integer").IsRequired();
        product.HasOne(entity => entity.Category).WithMany(entity => entity.Products)
            .HasForeignKey(entity => entity.CategoryId).OnDelete(DeleteBehavior.Restrict);
        product.HasIndex(entity => new { entity.CategoryId, entity.DeletedAt, entity.Available });
    }

    private static void ConfigureTables(ModelBuilder modelBuilder)
    {
        var table = modelBuilder.Entity<DiningTable>();
        table.ToTable("DiningTables");
        table.HasKey(entity => entity.Id);
        table.Property(entity => entity.Label).HasMaxLength(80).IsRequired();
        table.Property(entity => entity.QrTokenHash).HasMaxLength(64).IsFixedLength().IsRequired();
        table.HasIndex(entity => entity.QrTokenHash).IsUnique();
        table.HasIndex(entity => new { entity.IsActive, entity.DeletedAt });

        var account = modelBuilder.Entity<TableAccount>();
        account.ToTable("TableAccounts", tableBuilder => tableBuilder.HasCheckConstraint(
            "CK_TableAccounts_Status",
            "\"Status\" IN ('OPEN', 'CLOSE_REQUESTED', 'CLOSED')"));
        account.HasKey(entity => entity.Id);
        account.Property(entity => entity.Status).HasConversion(AccountStatusConverter).HasMaxLength(20).IsRequired();
        account.HasOne(entity => entity.DiningTable).WithMany(entity => entity.Accounts)
            .HasForeignKey(entity => entity.DiningTableId).OnDelete(DeleteBehavior.Restrict);
        account.HasOne(entity => entity.ClosedByUser).WithMany()
            .HasForeignKey(entity => entity.ClosedByUserId).OnDelete(DeleteBehavior.Restrict);
        account.HasIndex(entity => entity.DiningTableId).IsUnique()
            .HasFilter("\"Status\" <> 'CLOSED'").HasDatabaseName("IX_TableAccounts_OneActivePerTable");
        account.HasIndex(entity => new { entity.Status, entity.ClosedAt });

        var session = modelBuilder.Entity<TableOrderSession>();
        session.ToTable("TableOrderSessions");
        session.HasKey(entity => entity.Id);
        session.HasOne(entity => entity.DiningTable).WithMany()
            .HasForeignKey(entity => entity.DiningTableId).OnDelete(DeleteBehavior.Restrict);
        session.HasOne(entity => entity.TableAccount).WithMany(entity => entity.Sessions)
            .HasForeignKey(entity => entity.TableAccountId).OnDelete(DeleteBehavior.Restrict);
        session.HasIndex(entity => entity.DiningTableId).IsUnique()
            .HasFilter("\"IsActive\" = TRUE").HasDatabaseName("IX_TableOrderSessions_OneActivePerTable");
        session.HasIndex(entity => new { entity.TableAccountId, entity.IsActive });

        var participant = modelBuilder.Entity<TableOrderParticipant>();
        participant.ToTable("TableOrderParticipants");
        participant.HasKey(entity => entity.Id);
        participant.Property(entity => entity.Name).HasMaxLength(120).IsRequired();
        participant.Property(entity => entity.Observation).HasMaxLength(500);
        participant.Property(entity => entity.TokenHash).HasMaxLength(64).IsFixedLength().IsRequired();
        participant.HasOne(entity => entity.Session).WithMany(entity => entity.Participants)
            .HasForeignKey(entity => entity.SessionId).OnDelete(DeleteBehavior.Restrict);
        participant.HasIndex(entity => entity.TokenHash).IsUnique();
        participant.HasIndex(entity => new { entity.SessionId, entity.IsActive });

        var basketItem = modelBuilder.Entity<TableOrderItem>();
        basketItem.ToTable("TableOrderItems", tableBuilder => tableBuilder.HasCheckConstraint(
            "CK_TableOrderItems_Quantity",
            "\"Quantity\" BETWEEN 1 AND 99"));
        basketItem.HasKey(entity => entity.Id);
        basketItem.Property(entity => entity.Observation).HasMaxLength(500);
        basketItem.HasOne(entity => entity.Participant).WithMany(entity => entity.BasketItems)
            .HasForeignKey(entity => entity.ParticipantId).OnDelete(DeleteBehavior.Restrict);
        basketItem.HasOne(entity => entity.Product).WithMany(entity => entity.TableOrderItems)
            .HasForeignKey(entity => entity.ProductId).OnDelete(DeleteBehavior.Restrict);
        basketItem.HasIndex(entity => new { entity.ParticipantId, entity.ProductId }).IsUnique();
    }

    private static void ConfigureOrders(ModelBuilder modelBuilder)
    {
        var order = modelBuilder.Entity<Order>();
        order.ToTable("Orders", table =>
        {
            table.HasCheckConstraint("CK_Orders_Status", "\"Status\" IN ('PENDING_WAITRESS', 'SENT_TO_KITCHEN', 'PREPARING', 'READY', 'DELIVERED', 'CANCELLED')");
            table.HasCheckConstraint("CK_Orders_SubtotalCents_Positive", "\"SubtotalCents\" > 0");
            table.HasCheckConstraint("CK_Orders_TotalCents_Positive", "\"TotalCents\" > 0");
        });
        order.HasKey(entity => entity.Id);
        order.Property(entity => entity.CustomerName).HasMaxLength(120);
        order.Property(entity => entity.Status).HasConversion(OrderStatusConverter).HasMaxLength(24).IsRequired();
        order.Property(entity => entity.TrackingTokenHash).HasMaxLength(64).IsFixedLength();
        order.Property(entity => entity.ApprovedByRole).HasConversion(RoleConverter).HasMaxLength(16);
        order.HasOne(entity => entity.DiningTable).WithMany().HasForeignKey(entity => entity.DiningTableId).OnDelete(DeleteBehavior.Restrict);
        order.HasOne(entity => entity.TableAccount).WithMany(entity => entity.Orders).HasForeignKey(entity => entity.TableAccountId).OnDelete(DeleteBehavior.Restrict);
        order.HasOne(entity => entity.Session).WithMany(entity => entity.Orders).HasForeignKey(entity => entity.SessionId).OnDelete(DeleteBehavior.Restrict);
        order.HasOne(entity => entity.Participant).WithMany(entity => entity.Orders).HasForeignKey(entity => entity.ParticipantId).OnDelete(DeleteBehavior.Restrict);
        order.HasOne(entity => entity.ApprovedByUser).WithMany().HasForeignKey(entity => entity.ApprovedByUserId).OnDelete(DeleteBehavior.Restrict);
        order.HasIndex(entity => entity.TrackingTokenHash).IsUnique().HasFilter("\"TrackingTokenHash\" IS NOT NULL");
        order.HasIndex(entity => new { entity.Status, entity.CreatedAt });
        order.HasIndex(entity => new { entity.TableAccountId, entity.Status });

        var item = modelBuilder.Entity<OrderItem>();
        item.ToTable("OrderItems", table =>
        {
            table.HasCheckConstraint("CK_OrderItems_Quantity", "\"Quantity\" BETWEEN 1 AND 99");
            table.HasCheckConstraint("CK_OrderItems_UnitPriceCents_Positive", "\"UnitPriceCents\" > 0");
            table.HasCheckConstraint("CK_OrderItems_LineTotalCents_Positive", "\"LineTotalCents\" > 0");
        });
        item.HasKey(entity => entity.Id);
        item.Property(entity => entity.ProductNameSnapshot).HasMaxLength(120).IsRequired();
        item.Property(entity => entity.ParticipantNameSnapshot).HasMaxLength(120);
        item.Property(entity => entity.Observation).HasMaxLength(500);
        item.HasOne(entity => entity.Order).WithMany(entity => entity.Items)
            .HasForeignKey(entity => entity.OrderId).OnDelete(DeleteBehavior.Restrict);
        item.HasOne(entity => entity.Product).WithMany(entity => entity.OrderItems)
            .HasForeignKey(entity => entity.ProductId).OnDelete(DeleteBehavior.SetNull);
        item.HasOne(entity => entity.Participant).WithMany()
            .HasForeignKey(entity => entity.ParticipantId).OnDelete(DeleteBehavior.SetNull);
        item.HasIndex(entity => entity.OrderId);
        item.HasIndex(entity => entity.ProductId);
    }

    private static readonly ValueConverter<UserRole, string> RoleConverter = new(
        role => ToRoleStorage(role), value => FromRoleStorage(value));

    private static readonly ValueConverter<TableAccountStatus, string> AccountStatusConverter = new(
        status => ToAccountStatusStorage(status), value => FromAccountStatusStorage(value));

    private static readonly ValueConverter<OrderStatus, string> OrderStatusConverter = new(
        status => ToOrderStatusStorage(status), value => FromOrderStatusStorage(value));

    private static string ToRoleStorage(UserRole role) => role switch
    {
        UserRole.Owner => "OWNER",
        UserRole.Manager => "MANAGER",
        UserRole.Waiter => "WAITER",
        UserRole.Kitchen => "KITCHEN",
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };

    private static UserRole FromRoleStorage(string value) => value switch
    {
        "OWNER" => UserRole.Owner,
        "MANAGER" => UserRole.Manager,
        "WAITER" => UserRole.Waiter,
        "KITCHEN" => UserRole.Kitchen,
        _ => throw new ArgumentOutOfRangeException(nameof(value))
    };

    private static string ToAccountStatusStorage(TableAccountStatus status) => status switch
    {
        TableAccountStatus.Open => "OPEN",
        TableAccountStatus.CloseRequested => "CLOSE_REQUESTED",
        TableAccountStatus.Closed => "CLOSED",
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };

    private static TableAccountStatus FromAccountStatusStorage(string value) => value switch
    {
        "OPEN" => TableAccountStatus.Open,
        "CLOSE_REQUESTED" => TableAccountStatus.CloseRequested,
        "CLOSED" => TableAccountStatus.Closed,
        _ => throw new ArgumentOutOfRangeException(nameof(value))
    };

    private static string ToOrderStatusStorage(OrderStatus status) => status switch
    {
        OrderStatus.PendingWaitress => "PENDING_WAITRESS",
        OrderStatus.SentToKitchen => "SENT_TO_KITCHEN",
        OrderStatus.Preparing => "PREPARING",
        OrderStatus.Ready => "READY",
        OrderStatus.Delivered => "DELIVERED",
        OrderStatus.Cancelled => "CANCELLED",
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };

    private static OrderStatus FromOrderStatusStorage(string value) => value switch
    {
        "PENDING_WAITRESS" => OrderStatus.PendingWaitress,
        "SENT_TO_KITCHEN" => OrderStatus.SentToKitchen,
        "PREPARING" => OrderStatus.Preparing,
        "READY" => OrderStatus.Ready,
        "DELIVERED" => OrderStatus.Delivered,
        "CANCELLED" => OrderStatus.Cancelled,
        _ => throw new ArgumentOutOfRangeException(nameof(value))
    };
}
