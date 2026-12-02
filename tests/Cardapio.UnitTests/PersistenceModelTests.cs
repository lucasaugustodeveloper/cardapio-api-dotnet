using Cardapio.Domain;
using Cardapio.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class PersistenceModelTests
{
    private static CardapioDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<CardapioDbContext>()
            .UseSqlServer("Server=localhost;Database=ModelOnly;User ID=unused;Password=unused;TrustServerCertificate=True")
            .Options;

        return new CardapioDbContext(options);
    }

    [Fact]
    public void Sql_server_model_contains_every_phase_two_entity()
    {
        using var context = CreateContext();
        var entityNames = context.Model.GetEntityTypes().Select(entity => entity.ClrType.Name).ToHashSet();

        Assert.Equal(
            new[]
            {
                nameof(User), nameof(RefreshTokenFamily), nameof(RefreshToken), nameof(Category), nameof(Product),
                nameof(DiningTable), nameof(TableAccount), nameof(TableOrderSession), nameof(TableOrderParticipant),
                nameof(TableOrderItem), nameof(Order), nameof(OrderItem)
            }.Order(),
            entityNames.Order());
    }

    [Fact]
    public void User_email_is_unique_and_role_is_persisted_as_contract_name()
    {
        using var context = CreateContext();
        var user = context.Model.FindEntityType(typeof(User))!;
        var emailIndex = Assert.Single(user.GetIndexes(), index =>
            index.Properties.Select(property => property.Name).SequenceEqual([nameof(User.Email)]));
        var role = user.FindProperty(nameof(User.Role))!;

        Assert.True(emailIndex.IsUnique);
        Assert.Equal("OWNER", role.GetValueConverter()!.ConvertToProvider(UserRole.Owner));
        Assert.False(role.IsNullable);
    }

    [Fact]
    public void Product_price_is_a_positive_integer_cent_column_and_category_is_required()
    {
        using var context = CreateContext();
        var product = context.Model.FindEntityType(typeof(Product))!;
        var price = product.FindProperty(nameof(Product.PriceCents))!;
        var categoryId = product.FindProperty(nameof(Product.CategoryId))!;

        Assert.Equal(typeof(int), price.ClrType);
        Assert.Equal("int", price.GetColumnType());
        Assert.False(categoryId.IsNullable);
    }

    [Fact]
    public void Active_table_accounts_and_sessions_have_filtered_unique_indexes()
    {
        using var context = CreateContext();
        var account = context.Model.FindEntityType(typeof(TableAccount))!;
        var session = context.Model.FindEntityType(typeof(TableOrderSession))!;
        var activeAccounts = Assert.Single(account.GetIndexes(), index =>
            index.Properties.Select(property => property.Name).SequenceEqual([nameof(TableAccount.DiningTableId)]));
        var activeSessions = Assert.Single(session.GetIndexes(), index =>
            index.Properties.Select(property => property.Name).SequenceEqual([nameof(TableOrderSession.DiningTableId)]));

        Assert.True(activeAccounts.IsUnique);
        Assert.Equal("[Status] <> N'CLOSED'", activeAccounts.GetFilter());
        Assert.True(activeSessions.IsUnique);
        Assert.Equal("[IsActive] = 1", activeSessions.GetFilter());
    }

    [Fact]
    public void Participant_basket_is_unique_per_product_and_opaque_token_hashes_are_unique()
    {
        using var context = CreateContext();
        var basket = context.Model.FindEntityType(typeof(TableOrderItem))!;
        var participant = context.Model.FindEntityType(typeof(TableOrderParticipant))!;
        var table = context.Model.FindEntityType(typeof(DiningTable))!;
        var refresh = context.Model.FindEntityType(typeof(RefreshToken))!;

        Assert.Contains(basket.GetIndexes(), index =>
            index.IsUnique && index.Properties.Select(property => property.Name)
                .SequenceEqual([nameof(TableOrderItem.ParticipantId), nameof(TableOrderItem.ProductId)]));
        AssertUniqueIndex(participant, nameof(TableOrderParticipant.TokenHash));
        AssertUniqueIndex(table, nameof(DiningTable.QrTokenHash));
        AssertUniqueIndex(refresh, nameof(RefreshToken.TokenHash));
    }

    [Fact]
    public void Order_items_keep_financial_and_participant_snapshots()
    {
        using var context = CreateContext();
        var item = context.Model.FindEntityType(typeof(OrderItem))!;

        AssertRequired(item, nameof(OrderItem.ProductNameSnapshot));
        AssertRequired(item, nameof(OrderItem.UnitPriceCents));
        AssertRequired(item, nameof(OrderItem.LineTotalCents));
        Assert.True(item.FindProperty(nameof(OrderItem.ParticipantNameSnapshot))!.IsNullable);
        Assert.True(item.FindProperty(nameof(OrderItem.ParticipantId))!.IsNullable);
    }

    [Fact]
    public void Generated_sql_server_schema_uses_expected_tables_and_constraints()
    {
        using var context = CreateContext();
        var script = context.Database.GenerateCreateScript();

        Assert.Contains("CREATE TABLE [Users]", script, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE [Products]", script, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE [Orders]", script, StringComparison.Ordinal);
        Assert.Contains("CREATE UNIQUE INDEX [IX_TableOrderItems_ParticipantId_ProductId]", script, StringComparison.Ordinal);
        Assert.Contains("WHERE [Status] <> N'CLOSED'", script, StringComparison.Ordinal);
        Assert.Contains("CONSTRAINT [CK_Product_PriceCents_Positive] CHECK ([PriceCents] > 0)", script, StringComparison.Ordinal);
    }

    private static void AssertUniqueIndex(IEntityType entity, string propertyName)
    {
        Assert.Contains(entity.GetIndexes(), index =>
            index.IsUnique && index.Properties.Select(property => property.Name).SequenceEqual([propertyName]));
    }

    private static void AssertRequired(IEntityType entity, string propertyName) =>
        Assert.False(entity.FindProperty(propertyName)!.IsNullable);
}
