using Cardapio.Application.Orders;
using Cardapio.Application.Persistence;
using Cardapio.Domain;
using Cardapio.Infrastructure.PostgreSql.Orders;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Cardapio.IntegrationTests;

[Collection("PostgreSQL integration")]
public sealed class PostgreSqlOrderRepositoryContractTests(PostgreSqlIdentityDatabaseFixture fixture)
    : IClassFixture<PostgreSqlIdentityDatabaseFixture>
{
    [Fact]
    public async Task Created_order_keeps_price_and_name_snapshots_after_product_changes()
    {
        var (categoryId, productId) = await CreateProductAsync("Original name", 1234);
        var order = NewOrder(productId, "Original name", 1234);
        try
        {
            await using (var database = fixture.CreateContext())
            {
                IOrderRepository repository = new PostgreSqlOrderRepository(database);
                var created = await repository.CreateOrderWithSnapshotsAsync(order, CancellationToken.None);
                Assert.Equal(OrderCreationStatus.Created, created.Status);
                Assert.Equal(2468, created.Order?.TotalCents);
            }

            await using (var database = fixture.CreateContext())
            {
                var product = await database.Products.SingleAsync(value => value.Id == productId);
                product.Name = "New name";
                product.PriceCents = 4567;
                await database.SaveChangesAsync();
            }

            await using (var database = fixture.CreateContext())
            {
                IOrderRepository repository = new PostgreSqlOrderRepository(database);
                Assert.Null(await repository.GetTrackingAsync(order.Id, new string('b', 64), CancellationToken.None));
                var tracking = await repository.GetTrackingAsync(order.Id, order.TrackingTokenHash!, CancellationToken.None);
                Assert.NotNull(tracking);
                Assert.Equal(2468, tracking.TotalCents);
                var item = Assert.Single(tracking.Items);
                Assert.Equal("Original name", item.ProductName);
                Assert.Equal(1234, item.UnitPriceCents);
                Assert.Equal(2468, item.LineTotalCents);
            }
        }
        finally
        {
            await DeleteOrderAndProductAsync(order.Id, categoryId);
        }
    }

    [Fact]
    public async Task Stale_snapshot_and_unavailable_product_leave_no_order_rows()
    {
        var (categoryId, productId) = await CreateProductAsync("Current name", 1000);
        var stale = NewOrder(productId, "Old name", 1000);
        var unavailable = NewOrder(productId, "Current name", 1000);
        try
        {
            await using (var database = fixture.CreateContext())
            {
                IOrderRepository repository = new PostgreSqlOrderRepository(database);
                var result = await repository.CreateOrderWithSnapshotsAsync(stale, CancellationToken.None);
                Assert.Equal(OrderCreationStatus.Conflict, result.Status);
            }

            await using (var database = fixture.CreateContext())
            {
                var product = await database.Products.SingleAsync(value => value.Id == productId);
                product.Available = false;
                await database.SaveChangesAsync();
            }

            await using (var database = fixture.CreateContext())
            {
                IOrderRepository repository = new PostgreSqlOrderRepository(database);
                var result = await repository.CreateOrderWithSnapshotsAsync(unavailable, CancellationToken.None);
                Assert.Equal(OrderCreationStatus.UnavailableProducts, result.Status);
                Assert.Equal(productId, Assert.Single(result.UnavailableProductIds!));
                Assert.False(await database.Orders.AnyAsync(value => value.Id == stale.Id || value.Id == unavailable.Id));
            }
        }
        finally
        {
            await DeleteOrderAndProductAsync(stale.Id, categoryId);
            await DeleteOrderAndProductAsync(unavailable.Id, categoryId);
        }
    }

    [Fact]
    public async Task Conditional_status_change_reports_conflict_after_first_update()
    {
        var (categoryId, productId) = await CreateProductAsync("Status product", 1000);
        var order = NewOrder(productId, "Status product", 1000);
        try
        {
            await using (var database = fixture.CreateContext())
            {
                IOrderRepository repository = new PostgreSqlOrderRepository(database);
                Assert.Equal(OrderCreationStatus.Created,
                    (await repository.CreateOrderWithSnapshotsAsync(order, CancellationToken.None)).Status);
            }

            await using (var database = fixture.CreateContext())
            {
                IOrderRepository repository = new PostgreSqlOrderRepository(database);
                var first = await repository.ChangeStatusIfCurrentAsync(order.Id, OrderStatus.PendingWaitress,
                    OrderStatus.Cancelled, Guid.Empty, UserRole.Owner, DateTimeOffset.UtcNow, CancellationToken.None);
                var second = await repository.ChangeStatusIfCurrentAsync(order.Id, OrderStatus.PendingWaitress,
                    OrderStatus.Cancelled, Guid.Empty, UserRole.Owner, DateTimeOffset.UtcNow, CancellationToken.None);
                Assert.Equal(PersistenceWriteResult.Applied, first.Result);
                Assert.Equal("CANCELLED", first.Value?.Status);
                Assert.Equal(PersistenceWriteResult.Conflict, second.Result);
                Assert.Equal("CANCELLED", (await repository.GetAsync(order.Id, UserRole.Owner, CancellationToken.None))?.Status);
            }
        }
        finally
        {
            await DeleteOrderAndProductAsync(order.Id, categoryId);
        }
    }

    [Fact]
    public async Task Summary_accepts_explicit_non_utc_offsets_without_changing_the_instant()
    {
        var (categoryId, productId) = await CreateProductAsync("Summary product", 100);
        var order = NewOrder(productId, "Summary product", 100);
        order.CreatedAt = new DateTimeOffset(2020, 1, 1, 12, 0, 0, TimeSpan.Zero);
        try
        {
            await using (var database = fixture.CreateContext())
            {
                IOrderRepository repository = new PostgreSqlOrderRepository(database);
                Assert.Equal(OrderCreationStatus.Created,
                    (await repository.CreateOrderWithSnapshotsAsync(order, CancellationToken.None)).Status);
            }

            var from = new DateTimeOffset(2020, 1, 1, 8, 59, 0, TimeSpan.FromHours(-3));
            var to = new DateTimeOffset(2020, 1, 1, 9, 1, 0, TimeSpan.FromHours(-3));
            await using (var database = fixture.CreateContext())
            {
                IOrderRepository repository = new PostgreSqlOrderRepository(database);
                var summary = await repository.GetSummaryAsync(from, to, CancellationToken.None);
                Assert.Equal(1, summary.TotalOrders);
                Assert.Equal(from, summary.From);
                Assert.Equal(to, summary.To);
                Assert.Equal(0, (await repository.GetApprovalsSummaryAsync(from, to, CancellationToken.None)).TotalApprovals);
            }
        }
        finally
        {
            await DeleteOrderAndProductAsync(order.Id, categoryId);
        }
    }

    private async Task<(Guid CategoryId, Guid ProductId)> CreateProductAsync(string name, int priceCents)
    {
        await using var database = fixture.CreateContext();
        var category = new Category { Name = $"Orders {Guid.NewGuid():N}", CreatedAt = DateTimeOffset.UtcNow };
        var product = new Product
        {
            CategoryId = category.Id,
            Name = name,
            PriceCents = priceCents,
            Available = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        database.Categories.Add(category);
        database.Products.Add(product);
        await database.SaveChangesAsync();
        return (category.Id, product.Id);
    }

    private static Order NewOrder(Guid productId, string productName, int priceCents)
    {
        var order = new Order
        {
            CustomerName = "PostgreSQL order",
            Status = OrderStatus.PendingWaitress,
            SubtotalCents = priceCents * 2,
            TotalCents = priceCents * 2,
            TrackingTokenHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                Guid.NewGuid().ToByteArray())).ToLowerInvariant(),
            CreatedAt = DateTimeOffset.UtcNow
        };
        order.Items.Add(new OrderItem
        {
            ProductId = productId,
            ProductNameSnapshot = productName,
            UnitPriceCents = priceCents,
            Quantity = 2,
            LineTotalCents = priceCents * 2
        });
        return order;
    }

    private async Task DeleteOrderAndProductAsync(Guid orderId, Guid categoryId)
    {
        await using var database = fixture.CreateContext();
        await database.OrderItems.Where(value => value.OrderId == orderId).ExecuteDeleteAsync();
        await database.Orders.Where(value => value.Id == orderId).ExecuteDeleteAsync();
        await database.Products.Where(value => value.CategoryId == categoryId).ExecuteDeleteAsync();
        await database.Categories.Where(value => value.Id == categoryId).ExecuteDeleteAsync();
    }
}
