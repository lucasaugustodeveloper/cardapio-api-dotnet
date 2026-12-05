using Cardapio.Domain;
using Cardapio.Infrastructure.PostgreSql.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class PostgreSqlModelInvariantTests
{
    private static PostgreSqlDbContext CreateContext() => new(
        new DbContextOptionsBuilder<PostgreSqlDbContext>()
            .UseNpgsql("Host=localhost;Database=ModelOnly;Username=unused;Password=unused")
            .Options);

    [Fact]
    public void PostgreSql_schema_keeps_financial_status_and_quantity_checks()
    {
        using var context = CreateContext();
        var script = context.Database.GenerateCreateScript();

        foreach (var name in new[]
        {
            "CK_Product_PriceCents_Positive",
            "CK_TableAccounts_Status",
            "CK_TableOrderItems_Quantity",
            "CK_Orders_Status",
            "CK_Orders_SubtotalCents_Positive",
            "CK_Orders_TotalCents_Positive",
            "CK_OrderItems_Quantity",
            "CK_OrderItems_UnitPriceCents_Positive",
            "CK_OrderItems_LineTotalCents_Positive"
        })
        {
            Assert.Contains($"CONSTRAINT \"{name}\" CHECK", script, StringComparison.Ordinal);
        }

        Assert.Contains("\"PriceCents\" > 0", script, StringComparison.Ordinal);
        Assert.Contains("\"Quantity\" BETWEEN 1 AND 99", script, StringComparison.Ordinal);
        Assert.Contains("'CLOSE_REQUESTED'", script, StringComparison.Ordinal);
    }

    [Fact]
    public void PostgreSql_schema_keeps_filtered_unique_indexes_and_integer_money_columns()
    {
        using var context = CreateContext();
        var script = context.Database.GenerateCreateScript();

        Assert.Contains("CREATE UNIQUE INDEX \"IX_TableAccounts_OneActivePerTable\"", script, StringComparison.Ordinal);
        Assert.Contains("WHERE \"Status\" <> 'CLOSED'", script, StringComparison.Ordinal);
        Assert.Contains("CREATE UNIQUE INDEX \"IX_TableOrderSessions_OneActivePerTable\"", script, StringComparison.Ordinal);
        Assert.Contains("WHERE \"IsActive\" = TRUE", script, StringComparison.Ordinal);
        Assert.Contains("WHERE \"TrackingTokenHash\" IS NOT NULL", script, StringComparison.Ordinal);

        Assert.Equal("integer", context.Model.FindEntityType(typeof(Product))!
            .FindProperty(nameof(Product.PriceCents))!.GetColumnType());
        Assert.Equal("bigint", context.Model.FindEntityType(typeof(TableAccount))!
            .FindProperty(nameof(TableAccount.FinalTotalCents))!.GetColumnType());
        Assert.Equal("uuid", context.Model.FindEntityType(typeof(Order))!
            .FindProperty(nameof(Order.Id))!.GetColumnType());
        Assert.Equal("timestamp with time zone", context.Model.FindEntityType(typeof(Order))!
            .FindProperty(nameof(Order.CreatedAt))!.GetColumnType());
    }

    [Fact]
    public void PostgreSql_model_restricts_deletion_of_owned_history()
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

    [Fact]
    public void PostgreSql_migration_is_owned_by_the_new_provider()
    {
        using var context = CreateContext();

        Assert.Contains("InitialPostgreSqlModel", context.Database.GetMigrations().Single(), StringComparison.Ordinal);
        Assert.DoesNotContain("InitialDomainModel", context.Database.GetMigrations().Single(), StringComparison.Ordinal);

        var sql = context.GetService<IMigrator>().GenerateScript();
        Assert.Contains("CREATE TABLE \"Orders\"", sql, StringComparison.Ordinal);
        Assert.Contains("\"PriceCents\" integer NOT NULL", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE UNIQUE INDEX \"IX_TableAccounts_OneActivePerTable\"", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("uniqueidentifier", sql, StringComparison.OrdinalIgnoreCase);
    }
}
