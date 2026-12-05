using Cardapio.Application.Menu;
using Cardapio.Application.Persistence;
using Cardapio.Domain;
using Cardapio.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Cardapio.Infrastructure.Menu;

public sealed class MenuRepository(CardapioDbContext database) : IMenuRepository
{
    public async Task<IReadOnlyList<CategoryView>> ListCategoriesAsync(bool canManage, CancellationToken cancellationToken)
    {
        var categories = await database.Categories.AsNoTracking().OrderBy(category => category.Name)
            .Include(category => category.Products).ToArrayAsync(cancellationToken);
        return categories.Select(category => ToCategory(category, canManage)).ToArray();
    }

    public async Task<CategoryView?> GetCategoryAsync(Guid id, bool canManage, CancellationToken cancellationToken)
    {
        var category = await database.Categories.AsNoTracking().Include(value => value.Products)
            .SingleOrDefaultAsync(value => value.Id == id, cancellationToken);
        return category is null ? null : ToCategory(category, canManage);
    }

    public async Task<CategoryView> CreateCategoryAsync(string name, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var category = new Category { Name = name, CreatedAt = now };
        database.Categories.Add(category);
        await database.SaveChangesAsync(cancellationToken);
        return ToCategory(category, true);
    }

    public async Task<CategoryView?> UpdateCategoryAsync(Guid id, string name, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var category = await database.Categories.Include(value => value.Products)
            .SingleOrDefaultAsync(value => value.Id == id, cancellationToken);
        if (category is null) return null;
        category.Name = name;
        category.UpdatedAt = now;
        await database.SaveChangesAsync(cancellationToken);
        return ToCategory(category, true);
    }

    public async Task<MenuCategoryDeleteResult> DeleteCategoryAsync(Guid id, CancellationToken cancellationToken)
    {
        var category = await database.Categories.Include(value => value.Products)
            .SingleOrDefaultAsync(value => value.Id == id, cancellationToken);
        if (category is null) return MenuCategoryDeleteResult.NotFound;
        if (category.Products.Count != 0) return MenuCategoryDeleteResult.HasProducts;
        database.Categories.Remove(category);
        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 547 } sql
            && sql.Message.Contains("FK_Products_Categories_CategoryId", StringComparison.Ordinal))
        {
            return MenuCategoryDeleteResult.HasProducts;
        }
        return MenuCategoryDeleteResult.Deleted;
    }

    public async Task<ProductPage> SearchProductsAsync(ProductSearch search, CancellationToken cancellationToken)
    {
        var query = database.Products.AsNoTracking().Include(product => product.Category).AsQueryable();
        if (!search.CanManage)
        {
            query = query.Where(product => product.Available && product.DeletedAt == null);
        }
        else
        {
            if (search.Deleted.HasValue)
            {
                query = search.Deleted.Value
                    ? query.Where(product => product.DeletedAt != null)
                    : query.Where(product => product.DeletedAt == null);
            }
        }
        if (search.Available.HasValue) query = query.Where(product => product.Available == search.Available.Value);
        if (search.CategoryId.HasValue) query = query.Where(product => product.CategoryId == search.CategoryId.Value);
        if (!string.IsNullOrWhiteSpace(search.Name))
        {
            var name = search.Name.Trim().ToLowerInvariant();
            query = query.Where(product => product.Name.ToLower().Contains(name));
        }

        var total = await query.CountAsync(cancellationToken);
        var offset = (long)(search.Page - 1) * search.Limit;
        var items = offset >= total
            ? []
            : await query.OrderBy(product => product.Name).ThenBy(product => product.Id)
                .Skip((int)offset).Take(search.Limit).ToArrayAsync(cancellationToken);
        return new ProductPage(items.Select(product => ToProduct(product)).ToArray(), search.Page, search.Limit, total);
    }

    public async Task<ProductView?> GetProductAsync(Guid id, bool canManage, CancellationToken cancellationToken)
    {
        var product = await database.Products.AsNoTracking().Include(value => value.Category)
            .SingleOrDefaultAsync(value => value.Id == id
                && (canManage || (value.Available && value.DeletedAt == null)), cancellationToken);
        return product is null ? null : ToProduct(product);
    }

    public async Task<ProductView?> CreateProductAsync(MenuProductWrite input, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var categoryExists = await database.Categories.AnyAsync(category => category.Id == input.CategoryId, cancellationToken);
        if (!categoryExists) return null;
        var product = new Product
        {
            Name = input.Name,
            Description = input.Description,
            PriceCents = input.PriceCents,
            Available = input.Available,
            CategoryId = input.CategoryId,
            CreatedAt = now
        };
        database.Products.Add(product);
        await database.SaveChangesAsync(cancellationToken);
        product.Category = await database.Categories.SingleAsync(category => category.Id == input.CategoryId, cancellationToken);
        return ToProduct(product);
    }

    public async Task<ProductView?> UpdateProductAsync(Guid id, MenuProductChanges changes, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var product = await database.Products.Include(value => value.Category)
            .SingleOrDefaultAsync(value => value.Id == id && value.DeletedAt == null, cancellationToken);
        if (product is null) return null;
        if (changes.Name is not null) product.Name = changes.Name;
        if (changes.DescriptionSpecified) product.Description = changes.Description;
        if (changes.PriceCents.HasValue) product.PriceCents = changes.PriceCents.Value;
        if (changes.Available.HasValue) product.Available = changes.Available.Value;
        if (changes.CategoryId.HasValue)
        {
            if (!await database.Categories.AnyAsync(category => category.Id == changes.CategoryId.Value, cancellationToken))
                return null;
            product.CategoryId = changes.CategoryId.Value;
        }
        product.UpdatedAt = now;
        await database.SaveChangesAsync(cancellationToken);
        if (changes.CategoryId.HasValue)
            product.Category = await database.Categories.SingleAsync(category => category.Id == changes.CategoryId.Value, cancellationToken);
        return ToProduct(product);
    }

    public async Task<bool> SoftDeleteProductAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var product = await database.Products.SingleOrDefaultAsync(value => value.Id == id && value.DeletedAt == null, cancellationToken);
        if (product is null) return false;
        product.DeletedAt = now;
        product.UpdatedAt = now;
        await database.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static CategoryView ToCategory(Category category, bool canManage) => new(
        category.Id, category.Name,
        category.Products.Where(product => canManage || (product.Available && product.DeletedAt is null))
            .OrderBy(product => product.Name).Select(product => ToProduct(product, category.Name)).ToArray());

    private static ProductView ToProduct(Product product, string? categoryName = null) => new(
        product.Id, product.Name, product.Description, product.PriceCents / 100m, product.Available,
        product.DeletedAt, product.CategoryId, categoryName ?? product.Category.Name);
}
