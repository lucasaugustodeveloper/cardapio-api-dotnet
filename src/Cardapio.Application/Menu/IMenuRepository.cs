using Cardapio.Application.Persistence;

namespace Cardapio.Application.Menu;

/// <summary>
/// Persistence boundary for menu queries and writes. Search, visibility, and paging inputs are typed;
/// implementations own database-specific query translation and category-delete constraint handling.
/// </summary>
public interface IMenuRepository
{
    Task<IReadOnlyList<CategoryView>> ListCategoriesAsync(bool canManage, CancellationToken cancellationToken);
    Task<CategoryView?> GetCategoryAsync(Guid id, bool canManage, CancellationToken cancellationToken);
    Task<CategoryView> CreateCategoryAsync(string name, DateTimeOffset now, CancellationToken cancellationToken);
    Task<CategoryView?> UpdateCategoryAsync(Guid id, string name, DateTimeOffset now, CancellationToken cancellationToken);
    Task<MenuCategoryDeleteResult> DeleteCategoryAsync(Guid id, CancellationToken cancellationToken);

    Task<ProductPage> SearchProductsAsync(ProductSearch search, CancellationToken cancellationToken);
    Task<ProductView?> GetProductAsync(Guid id, bool canManage, CancellationToken cancellationToken);
    Task<ProductView?> CreateProductAsync(MenuProductWrite product, DateTimeOffset now, CancellationToken cancellationToken);
    Task<ProductView?> UpdateProductAsync(Guid id, MenuProductChanges changes, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> SoftDeleteProductAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>Already validated product data, including money as integer cents.</summary>
public sealed record MenuProductWrite(string Name, string? Description, int PriceCents, bool Available, Guid CategoryId);

/// <summary>Nullable fields mean unchanged, except DescriptionSpecified permits clearing the description.</summary>
public sealed record MenuProductChanges(string? Name, string? Description, bool DescriptionSpecified,
    int? PriceCents, bool? Available, Guid? CategoryId);
