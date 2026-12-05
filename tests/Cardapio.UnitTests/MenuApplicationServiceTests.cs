using Cardapio.Application.Menu;
using Cardapio.Application.Persistence;
using Cardapio.Application.Time;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class MenuApplicationServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Create_product_converts_reais_to_cents_and_trims_mutable_text()
    {
        var categoryId = Guid.NewGuid();
        var repository = new RecordingMenuRepository { CreatedProduct = Product(categoryId, 12.34m) };
        var service = new MenuService(repository, new FixedClock());

        var result = await service.CreateProductAsync(
            new NewProduct("  Suco  ", "  Gelado  ", 12.34m, true, categoryId), default);

        Assert.Equal(repository.CreatedProduct, result);
        Assert.Equal(new MenuProductWrite("Suco", "Gelado", 1234, true, categoryId), repository.ProductWrite);
        Assert.Equal(Now, repository.WriteTime);
    }

    [Fact]
    public async Task Update_product_preserves_description_clear_and_converts_price()
    {
        var categoryId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var repository = new RecordingMenuRepository { UpdatedProduct = Product(categoryId, 8.75m) };
        var service = new MenuService(repository, new FixedClock());

        var result = await service.UpdateProductAsync(productId,
            new ProductChanges("  Chá  ", null, true, 8.75m, false, categoryId), default);

        Assert.Equal(repository.UpdatedProduct, result);
        Assert.Equal(productId, repository.UpdatedProductId);
        Assert.Equal(new MenuProductChanges("Chá", null, true, 875, false, categoryId), repository.ProductChanges);
        Assert.Equal(Now, repository.WriteTime);
    }

    [Theory]
    [InlineData(0, 400)]
    [InlineData(1.001, 400)]
    [InlineData(21474836.48, 422)]
    public async Task Invalid_product_price_fails_before_repository_write(decimal price, int statusCode)
    {
        var repository = new RecordingMenuRepository();
        var service = new MenuService(repository, new FixedClock());

        var error = await Assert.ThrowsAsync<MenuOperationException>(() => service.CreateProductAsync(
            new NewProduct("Suco", null, price, true, Guid.NewGuid()), default));

        Assert.Equal(statusCode, error.StatusCode);
        Assert.Null(repository.ProductWrite);
    }

    [Theory]
    [InlineData(MenuCategoryDeleteResult.Deleted, true)]
    [InlineData(MenuCategoryDeleteResult.HasProducts, false)]
    [InlineData(MenuCategoryDeleteResult.NotFound, null)]
    public async Task Delete_category_preserves_service_outcomes(MenuCategoryDeleteResult outcome, bool? expected)
    {
        var repository = new RecordingMenuRepository { CategoryDeleteResult = outcome };
        var service = new MenuService(repository, new FixedClock());

        Assert.Equal(expected, await service.DeleteCategoryAsync(Guid.NewGuid(), default));
    }

    private static ProductView Product(Guid categoryId, decimal price) =>
        new(Guid.NewGuid(), "Suco", null, price, true, null, categoryId, "Bebidas");

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    private sealed class RecordingMenuRepository : IMenuRepository
    {
        public ProductView? CreatedProduct { get; init; }
        public ProductView? UpdatedProduct { get; init; }
        public MenuCategoryDeleteResult CategoryDeleteResult { get; init; }
        public MenuProductWrite? ProductWrite { get; private set; }
        public MenuProductChanges? ProductChanges { get; private set; }
        public Guid? UpdatedProductId { get; private set; }
        public DateTimeOffset? WriteTime { get; private set; }

        public Task<IReadOnlyList<CategoryView>> ListCategoriesAsync(bool canManage, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<CategoryView?> GetCategoryAsync(Guid id, bool canManage, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<CategoryView> CreateCategoryAsync(string name, DateTimeOffset now, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<CategoryView?> UpdateCategoryAsync(Guid id, string name, DateTimeOffset now, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<MenuCategoryDeleteResult> DeleteCategoryAsync(Guid id, CancellationToken ct) =>
            Task.FromResult(CategoryDeleteResult);
        public Task<ProductPage> SearchProductsAsync(ProductSearch search, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<ProductView?> GetProductAsync(Guid id, bool canManage, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<ProductView?> CreateProductAsync(MenuProductWrite product, DateTimeOffset now, CancellationToken ct)
        {
            ProductWrite = product;
            WriteTime = now;
            return Task.FromResult(CreatedProduct);
        }
        public Task<ProductView?> UpdateProductAsync(Guid id, MenuProductChanges changes, DateTimeOffset now, CancellationToken ct)
        {
            UpdatedProductId = id;
            ProductChanges = changes;
            WriteTime = now;
            return Task.FromResult(UpdatedProduct);
        }
        public Task<bool> SoftDeleteProductAsync(Guid id, DateTimeOffset now, CancellationToken ct) =>
            throw new NotImplementedException();
    }
}
