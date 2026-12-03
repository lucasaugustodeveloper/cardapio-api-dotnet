using Cardapio.Application.Identity;
using Cardapio.Application.Security;
using Cardapio.Application.Time;
using Cardapio.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cardapio.Infrastructure.Persistence;

public sealed class DevelopmentDemoSeeder(
    CardapioDbContext database,
    IPasswordHashingService passwordHasher,
    IOpaqueTokenService tokens,
    IClock clock)
{
    public static readonly Guid DemoOrderId = Guid.Parse("80000000-0000-4000-8000-000000000001");
    private static readonly Guid AdminId = Guid.Parse("90000000-0000-4000-8000-000000000001");
    private static readonly Guid WaiterId = Guid.Parse("90000000-0000-4000-8000-000000000002");
    private static readonly Guid KitchenId = Guid.Parse("90000000-0000-4000-8000-000000000003");
    private static readonly Guid CategoryId = Guid.Parse("91000000-0000-4000-8000-000000000001");
    private static readonly Guid ProductId = Guid.Parse("92000000-0000-4000-8000-000000000001");
    private static readonly Guid TableId = Guid.Parse("93000000-0000-4000-8000-000000000001");
    private static readonly Guid AccountId = Guid.Parse("94000000-0000-4000-8000-000000000001");
    private static readonly Guid SessionId = Guid.Parse("95000000-0000-4000-8000-000000000001");
    private static readonly Guid ParticipantId = Guid.Parse("96000000-0000-4000-8000-000000000001");
    private static readonly Guid OrderItemId = Guid.Parse("81000000-0000-4000-8000-000000000001");
    private const string DemoQrToken = "mesa-demo-token-2026";
    private const string DemoParticipantToken = "participante-demo-token-2026";
    private const string DemoTrackingToken = "pedido-demo-token-2026";

    public async Task SeedAsync(string environmentName, CancellationToken cancellationToken = default)
    {
        if (!string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The demonstration seed is available only in Development.");
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var now = clock.UtcNow;
        await EnsureUserAsync(AdminId, "Admin Demo", "admin@example.com", "CardapioDemo2026!", UserRole.Owner, now, cancellationToken);
        await EnsureUserAsync(WaiterId, "Garçom Demo", "garcom@example.com", "CardapioGarcom2026!", UserRole.Waiter, now, cancellationToken);
        await EnsureUserAsync(KitchenId, "Cozinha Demo", "cozinha@example.com", "CardapioCozinha2026!", UserRole.Kitchen, now, cancellationToken);
        await EnsureCategoryAsync(now, cancellationToken);
        await EnsureProductAsync(now, cancellationToken);
        await EnsureTableFlowAsync(now, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task EnsureUserAsync(Guid id, string name, string email, string password, UserRole role,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var user = await database.Users.SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (user is not null) return;
        if (await database.Users.AnyAsync(row => row.Email == email, cancellationToken))
            throw new InvalidOperationException($"A different local user already uses {email}.");

        user = new User { Id = id, Name = name, Email = email, Role = role, IsActive = true, CreatedAt = now };
        user.PasswordHash = passwordHasher.Hash(user, password);
        database.Users.Add(user);
    }

    private async Task EnsureCategoryAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await database.Categories.AnyAsync(row => row.Id == CategoryId, cancellationToken)) return;
        database.Categories.Add(new Category { Id = CategoryId, Name = "Demonstração", CreatedAt = now });
    }

    private async Task EnsureProductAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await database.Products.AnyAsync(row => row.Id == ProductId, cancellationToken)) return;
        database.Products.Add(new Product
        {
            Id = ProductId,
            CategoryId = CategoryId,
            Name = "Prato Demo",
            Description = "Produto local para executar os exemplos HTTP.",
            PriceCents = 1250,
            Available = true,
            CreatedAt = now
        });
    }

    private async Task EnsureTableFlowAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await database.Orders.AnyAsync(row => row.Id == DemoOrderId, cancellationToken)) return;

        if (!await database.DiningTables.AnyAsync(row => row.Id == TableId, cancellationToken))
        {
            database.DiningTables.Add(new DiningTable
            {
                Id = TableId,
                Label = "Mesa Demo",
                IsActive = true,
                QrTokenHash = tokens.Hash(DemoQrToken),
                CreatedAt = now
            });
        }

        if (!await database.TableAccounts.AnyAsync(row => row.Id == AccountId, cancellationToken))
            database.TableAccounts.Add(new TableAccount { Id = AccountId, DiningTableId = TableId, Status = TableAccountStatus.Open, OpenedAt = now });
        if (!await database.TableOrderSessions.AnyAsync(row => row.Id == SessionId, cancellationToken))
            database.TableOrderSessions.Add(new TableOrderSession { Id = SessionId, DiningTableId = TableId, TableAccountId = AccountId, IsActive = true, CreatedAt = now });
        if (!await database.TableOrderParticipants.AnyAsync(row => row.Id == ParticipantId, cancellationToken))
            database.TableOrderParticipants.Add(new TableOrderParticipant
            {
                Id = ParticipantId,
                SessionId = SessionId,
                Name = "Cliente Demo",
                TokenHash = tokens.Hash(DemoParticipantToken),
                IsActive = true,
                JoinedAt = now
            });

        database.Orders.Add(new Order
        {
            Id = DemoOrderId,
            CustomerName = "Cliente Demo",
            DiningTableId = TableId,
            TableAccountId = AccountId,
            SessionId = SessionId,
            ParticipantId = ParticipantId,
            Status = OrderStatus.PendingWaitress,
            SubtotalCents = 1250,
            TotalCents = 1250,
            TrackingTokenHash = tokens.Hash(DemoTrackingToken),
            CreatedAt = now,
            Items =
            {
                new OrderItem
                {
                    Id = OrderItemId,
                    OrderId = DemoOrderId,
                    ProductId = ProductId,
                    ParticipantId = ParticipantId,
                    ProductNameSnapshot = "Prato Demo",
                    UnitPriceCents = 1250,
                    LineTotalCents = 1250,
                    Quantity = 1,
                    ParticipantNameSnapshot = "Cliente Demo"
                }
            }
        });
    }
}
