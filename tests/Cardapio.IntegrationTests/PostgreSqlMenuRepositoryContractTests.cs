using Cardapio.Application.Menu;
using Cardapio.Application.Persistence;
using Cardapio.Infrastructure.PostgreSql.Menu;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Cardapio.IntegrationTests;

[Collection("PostgreSQL integration")]
public sealed class PostgreSqlMenuRepositoryContractTests(PostgreSqlIdentityDatabaseFixture fixture)
    : IClassFixture<PostgreSqlIdentityDatabaseFixture>
{
    [Fact]
    public async Task Public_search_ignores_case_and_hides_unavailable_or_deleted_products()
    {
        var now = DateTimeOffset.UtcNow;
        Guid categoryId = Guid.Empty;
        try
        {
            await using var database = fixture.CreateContext();
            IMenuRepository repository = new PostgreSqlMenuRepository(database);
            var category = await repository.CreateCategoryAsync($"Coffee {Guid.NewGuid():N}", now, CancellationToken.None);
            categoryId = category.Id;

            var visible = await repository.CreateProductAsync(new MenuProductWrite("Cappuccino", null, 1234, true,
                categoryId), now, CancellationToken.None);
            var unavailable = await repository.CreateProductAsync(new MenuProductWrite("CAPPUCCINO iced", null, 1300,
                false, categoryId), now, CancellationToken.None);
            var deleted = await repository.CreateProductAsync(new MenuProductWrite("Cappuccino large", null, 1500,
                true, categoryId), now, CancellationToken.None);
            Assert.NotNull(visible);
            Assert.NotNull(unavailable);
            Assert.NotNull(deleted);
            Assert.True(await repository.SoftDeleteProductAsync(deleted.Id, now.AddMinutes(1), CancellationToken.None));

            var publicPage = await repository.SearchProductsAsync(new ProductSearch("PUCC", categoryId, null, null,
                1, 20, false), CancellationToken.None);
            Assert.Equal(1, publicPage.TotalItems);
            Assert.Equal(visible.Id, Assert.Single(publicPage.Items).Id);
            Assert.Equal(12.34m, publicPage.Items[0].Price);

            var deletedPage = await repository.SearchProductsAsync(new ProductSearch("pucc", categoryId, null, true,
                1, 20, true), CancellationToken.None);
            Assert.Equal(deleted.Id, Assert.Single(deletedPage.Items).Id);
            Assert.Null(await repository.GetProductAsync(unavailable.Id, false, CancellationToken.None));
            Assert.NotNull(await repository.GetProductAsync(unavailable.Id, true, CancellationToken.None));
        }
        finally
        {
            await DeleteCategoryDataAsync(categoryId);
        }
    }

    [Fact]
    public async Task Category_delete_rejects_any_linked_product_even_after_soft_delete()
    {
        var now = DateTimeOffset.UtcNow;
        Guid categoryId = Guid.Empty;
        try
        {
            await using var database = fixture.CreateContext();
            IMenuRepository repository = new PostgreSqlMenuRepository(database);
            var category = await repository.CreateCategoryAsync($"Linked {Guid.NewGuid():N}", now, CancellationToken.None);
            categoryId = category.Id;
            var product = await repository.CreateProductAsync(new MenuProductWrite("Linked product", null, 100,
                true, categoryId), now, CancellationToken.None);
            Assert.NotNull(product);
            Assert.True(await repository.SoftDeleteProductAsync(product.Id, now.AddMinutes(1), CancellationToken.None));

            Assert.Equal(MenuCategoryDeleteResult.HasProducts,
                await repository.DeleteCategoryAsync(categoryId, CancellationToken.None));
        }
        finally
        {
            await DeleteCategoryDataAsync(categoryId);
        }
    }

    private async Task DeleteCategoryDataAsync(Guid categoryId)
    {
        if (categoryId == Guid.Empty) return;
        await using var database = fixture.CreateContext();
        await database.Products.Where(value => value.CategoryId == categoryId).ExecuteDeleteAsync();
        await database.Categories.Where(value => value.Id == categoryId).ExecuteDeleteAsync();
    }
}
