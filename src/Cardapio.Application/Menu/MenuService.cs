using Cardapio.Application.Time;
using Cardapio.Domain;

namespace Cardapio.Application.Menu;

public sealed class MenuService(IMenuRepository repository, IClock clock) : IMenuService
{
    public Task<IReadOnlyList<CategoryView>> ListCategoriesAsync(bool canManage, CancellationToken cancellationToken) =>
        repository.ListCategoriesAsync(canManage, cancellationToken);

    public Task<CategoryView?> GetCategoryAsync(Guid id, bool canManage, CancellationToken cancellationToken) =>
        repository.GetCategoryAsync(id, canManage, cancellationToken);

    public Task<CategoryView> CreateCategoryAsync(string name, CancellationToken cancellationToken) =>
        repository.CreateCategoryAsync(name.Trim(), clock.UtcNow, cancellationToken);

    public Task<CategoryView?> UpdateCategoryAsync(Guid id, string name, CancellationToken cancellationToken) =>
        repository.UpdateCategoryAsync(id, name.Trim(), clock.UtcNow, cancellationToken);

    public async Task<bool?> DeleteCategoryAsync(Guid id, CancellationToken cancellationToken) =>
        await repository.DeleteCategoryAsync(id, cancellationToken) switch
        {
            Persistence.MenuCategoryDeleteResult.Deleted => true,
            Persistence.MenuCategoryDeleteResult.HasProducts => false,
            Persistence.MenuCategoryDeleteResult.NotFound => null,
            _ => throw new InvalidOperationException("Unknown category delete result.")
        };

    public Task<ProductPage> ListProductsAsync(ProductSearch search, CancellationToken cancellationToken) =>
        repository.SearchProductsAsync(search, cancellationToken);

    public Task<ProductView?> GetProductAsync(Guid id, bool canManage, CancellationToken cancellationToken) =>
        repository.GetProductAsync(id, canManage, cancellationToken);

    public Task<ProductView?> CreateProductAsync(NewProduct product, CancellationToken cancellationToken) =>
        repository.CreateProductAsync(new MenuProductWrite(product.Name.Trim(), product.Description?.Trim(),
            ToCents(product.Price), product.Available, product.CategoryId), clock.UtcNow, cancellationToken);

    public Task<ProductView?> UpdateProductAsync(Guid id, ProductChanges changes, CancellationToken cancellationToken) =>
        repository.UpdateProductAsync(id, new MenuProductChanges(changes.Name?.Trim(),
            changes.Description?.Trim(), changes.DescriptionSpecified,
            changes.Price.HasValue ? ToCents(changes.Price.Value) : null,
            changes.Available, changes.CategoryId), clock.UtcNow, cancellationToken);

    public Task<bool> DeleteProductAsync(Guid id, CancellationToken cancellationToken) =>
        repository.SoftDeleteProductAsync(id, clock.UtcNow, cancellationToken);

    private static int ToCents(decimal price)
    {
        if (!PriceCents.TryFromReais(price, out var cents))
        {
            throw new MenuOperationException(price > int.MaxValue / 100m ? 422 : 400, "Invalid product price.");
        }

        return cents.Value;
    }
}
