using Cardapio.Domain;
using Cardapio.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class SqlServerModelInvariantTests
{
    private static CardapioDbContext CreateContext() => new(
        new DbContextOptionsBuilder<CardapioDbContext>()
            .UseSqlServer("Server=localhost;Database=ModelOnly;User ID=unused;Password=unused;TrustServerCertificate=True")
            .Options);

    [Fact]
    public void Sql_server_schema_keeps_financial_status_and_quantity_checks()
    {
        using var context = CreateContext();
        var sql = context.Database.GenerateCreateScript();

        foreach (var (name, expression) in new[]
        {
            ("CK_Product_PriceCents_Positive", "[PriceCents] > 0"),
            ("CK_TableAccounts_Status", "[Status] IN (N'OPEN', N'CLOSE_REQUESTED', N'CLOSED')"),
            ("CK_TableOrderItems_Quantity", "[Quantity] BETWEEN 1 AND 99"),
            ("CK_Orders_Status", "[Status] IN (N'PENDING_WAITRESS', N'SENT_TO_KITCHEN', N'PREPARING', N'READY', N'DELIVERED', N'CANCELLED')"),
            ("CK_Orders_SubtotalCents_Positive", "[SubtotalCents] > 0"),
            ("CK_Orders_TotalCents_Positive", "[TotalCents] > 0"),
            ("CK_OrderItems_Quantity", "[Quantity] BETWEEN 1 AND 99"),
            ("CK_OrderItems_UnitPriceCents_Positive", "[UnitPriceCents] > 0"),
            ("CK_OrderItems_LineTotalCents_Positive", "[LineTotalCents] > 0")
        })
        {
            Assert.Contains($"CONSTRAINT [{name}] CHECK ({expression})", sql, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Sql_server_schema_keeps_filtered_unique_indexes_and_integer_money_columns()
    {
        using var context = CreateContext();
        var sql = context.Database.GenerateCreateScript();

        Assert.Contains("CREATE UNIQUE INDEX [IX_TableAccounts_OneActivePerTable]", sql, StringComparison.Ordinal);
        Assert.Contains("WHERE [Status] <> N'CLOSED'", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE UNIQUE INDEX [IX_TableOrderSessions_OneActivePerTable]", sql, StringComparison.Ordinal);
        Assert.Contains("WHERE [IsActive] = 1", sql, StringComparison.Ordinal);
        Assert.Contains("WHERE [TrackingTokenHash] IS NOT NULL", sql, StringComparison.Ordinal);
        Assert.Equal("int", context.Model.FindEntityType(typeof(Product))!
            .FindProperty(nameof(Product.PriceCents))!.GetColumnType());
        Assert.Equal("bigint", context.Model.FindEntityType(typeof(TableAccount))!
            .FindProperty(nameof(TableAccount.FinalTotalCents))!.GetColumnType());
        Assert.Equal("uniqueidentifier", context.Model.FindEntityType(typeof(Order))!
            .FindProperty(nameof(Order.Id))!.GetColumnType());
    }

    [Fact]
    public void Sql_server_model_restricts_deletion_of_owned_history()
    {
        using var context = CreateContext();
        var order = context.Model.FindEntityType(typeof(Order))!;
        var session = context.Model.FindEntityType(typeof(TableOrderSession))!;
        var token = context.Model.FindEntityType(typeof(RefreshToken))!;

        Assert.Equal(DeleteBehavior.Restrict, order.GetForeignKeys().Single(key =>
            key.Properties.Single().Name == nameof(Order.TableAccountId)).DeleteBehavior);
        Assert.Equal(DeleteBehavior.Restrict, session.GetForeignKeys().Single(key =>
            key.Properties.Single().Name == nameof(TableOrderSession.TableAccountId)).DeleteBehavior);
        Assert.Equal(DeleteBehavior.Restrict, token.GetForeignKeys().Single(key =>
            key.Properties.Single().Name == nameof(RefreshToken.FamilyId)).DeleteBehavior);
    }
}
