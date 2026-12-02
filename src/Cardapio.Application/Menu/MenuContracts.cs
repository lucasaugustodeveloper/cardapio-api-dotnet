using Cardapio.Domain;

namespace Cardapio.Application.Menu;

public sealed record CategoryView(Guid Id, string Name, IReadOnlyList<ProductView> Products);
public sealed record ProductView(Guid Id, string Name, string? Description, decimal Price, bool Available, DateTimeOffset? DeletedAt, Guid CategoryId, string CategoryName);
public sealed record ProductSearch(string? Name, Guid? CategoryId, bool? Available, bool? Deleted, int Page, int Limit, bool CanManage);
public sealed record ProductPage(IReadOnlyList<ProductView> Items, int Page, int Limit, int TotalItems);
public sealed record NewProduct(string Name, string? Description, decimal Price, bool Available, Guid CategoryId);
public sealed record ProductChanges(string? Name, string? Description, bool DescriptionSpecified, decimal? Price, bool? Available, Guid? CategoryId);

public interface IMenuService
{
    Task<IReadOnlyList<CategoryView>> ListCategoriesAsync(bool canManage, CancellationToken cancellationToken);
    Task<CategoryView?> GetCategoryAsync(Guid id, bool canManage, CancellationToken cancellationToken);
    Task<CategoryView> CreateCategoryAsync(string name, CancellationToken cancellationToken);
    Task<CategoryView?> UpdateCategoryAsync(Guid id, string name, CancellationToken cancellationToken);
    Task<bool?> DeleteCategoryAsync(Guid id, CancellationToken cancellationToken);
    Task<ProductPage> ListProductsAsync(ProductSearch search, CancellationToken cancellationToken);
    Task<ProductView?> GetProductAsync(Guid id, bool canManage, CancellationToken cancellationToken);
    Task<ProductView?> CreateProductAsync(NewProduct product, CancellationToken cancellationToken);
    Task<ProductView?> UpdateProductAsync(Guid id, ProductChanges changes, CancellationToken cancellationToken);
    Task<bool> DeleteProductAsync(Guid id, CancellationToken cancellationToken);
}

public sealed class MenuOperationException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}
