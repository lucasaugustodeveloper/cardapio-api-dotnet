using System.Globalization;
using System.Text.Json;
using Cardapio.Api.Http;
using Cardapio.Application.Menu;

namespace Cardapio.Api.Menu;

public static class MenuEndpointExtensions
{
    public static void MapMenuEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/categories", ListCategoriesAsync).WithName("ListCategories").WithTags("Categories")
            .WithApiErrorResponses().Produces<CategoryResponse[]>(200);
        api.MapGet("/categories/{id:guid}", GetCategoryAsync).WithName("GetCategory").WithTags("Categories")
            .WithApiErrorResponses().Produces<CategoryResponse>(200).Produces(404);
        var categories = api.MapGroup("/categories").RequireAuthorization("Managers").WithTags("Categories");
        categories.MapPost("", CreateCategoryAsync).WithName("CreateCategory").WithApiErrorResponses()
            .Produces<CategoryResponse>(201);
        categories.MapPut("/{id:guid}", UpdateCategoryAsync).WithName("UpdateCategory").WithApiErrorResponses()
            .Produces<CategoryResponse>(200).Produces(404);
        categories.MapDelete("/{id:guid}", DeleteCategoryAsync).WithName("DeleteCategory").WithApiErrorResponses()
            .Produces(204).Produces(404).Produces(409);

        api.MapGet("/products", ListProductsAsync).WithName("ListProducts").WithTags("Products")
            .WithApiErrorResponses().Produces<ProductPageResponse>(200);
        api.MapGet("/products/{id:guid}", GetProductAsync).WithName("GetProduct").WithTags("Products")
            .WithApiErrorResponses().Produces<ProductResponse>(200).Produces(404);
        var products = api.MapGroup("/products").RequireAuthorization("Managers").WithTags("Products");
        products.MapPost("", CreateProductAsync).WithName("CreateProduct").WithApiErrorResponses()
            .Produces<ProductResponse>(201).Produces(422);
        products.MapPut("/{id:guid}", UpdateProductAsync).WithName("UpdateProduct").WithApiErrorResponses()
            .Produces<ProductResponse>(200).Produces(404).Produces(422);
        products.MapDelete("/{id:guid}", DeleteProductAsync).WithName("DeleteProduct").WithApiErrorResponses()
            .Produces(204).Produces(404);
    }

    private static async Task<IResult> ListCategoriesAsync(HttpContext http, IMenuService menu, CancellationToken ct)
    {
        var result = await menu.ListCategoriesAsync(CanManage(http), ct);
        return Results.Ok(result.Select(ToCategoryResponse).ToArray());
    }

    private static async Task<IResult> GetCategoryAsync(Guid id, HttpContext http, IMenuService menu, CancellationToken ct)
    {
        var result = await menu.GetCategoryAsync(id, CanManage(http), ct);
        return result is null ? Results.NotFound() : Results.Ok(ToCategoryResponse(result));
    }

    private static async Task<IResult> CreateCategoryAsync(CategoryRequest? request, IMenuService menu, CancellationToken ct)
    {
        ValidateCategoryName(request?.Name);
        var result = await menu.CreateCategoryAsync(request!.Name!, ct);
        return Results.Created($"/api/categories/{result.Id}", ToCategoryResponse(result));
    }

    private static async Task<IResult> UpdateCategoryAsync(Guid id, CategoryRequest? request, IMenuService menu, CancellationToken ct)
    {
        ValidateCategoryName(request?.Name);
        var result = await menu.UpdateCategoryAsync(id, request!.Name!, ct);
        return result is null ? Results.NotFound() : Results.Ok(ToCategoryResponse(result));
    }

    private static async Task<IResult> DeleteCategoryAsync(Guid id, IMenuService menu, CancellationToken ct)
    {
        var result = await menu.DeleteCategoryAsync(id, ct);
        if (result is null) return Results.NotFound();
        if (!result.Value) throw new ApiException(409, "Category has products and cannot be deleted.");
        return Results.NoContent();
    }

    private static async Task<IResult> ListProductsAsync(
        HttpContext http, IMenuService menu, string? name, string? categoryId, string? available,
        string? deleted, string? page, string? limit, CancellationToken ct)
    {
        var canManage = CanManage(http);
        if (!TryOptionalGuid(categoryId, out var parsedCategoryId)
            || !TryOptionalBoolean(available, out var parsedAvailable)
            || !TryOptionalBoolean(deleted, out var parsedDeleted)
            || !TryPositiveInteger(page, 1, out var parsedPage)
            || !TryPositiveInteger(limit, 20, out var parsedLimit)
            || parsedLimit > 20
            || (!canManage && deleted is not null))
        {
            throw InvalidInput();
        }
        var result = await menu.ListProductsAsync(new ProductSearch(
            name, parsedCategoryId, parsedAvailable, parsedDeleted, parsedPage, parsedLimit, canManage), ct);
        return Results.Ok(new ProductPageResponse(result.Items.Select(ToProductResponse).ToArray(),
            new ProductMeta(result.Page, result.Limit, result.TotalItems,
                (long)result.Page * result.Limit < result.TotalItems)));
    }

    private static async Task<IResult> GetProductAsync(Guid id, HttpContext http, IMenuService menu, CancellationToken ct)
    {
        var result = await menu.GetProductAsync(id, CanManage(http), ct);
        return result is null ? Results.NotFound() : Results.Ok(ToProductResponse(result));
    }

    private static async Task<IResult> CreateProductAsync(ProductRequest? request, IMenuService menu, CancellationToken ct)
    {
        ValidateProduct(request);
        var result = await menu.CreateProductAsync(new NewProduct(request!.Name!.Trim(), request.Description,
            ValidatePrice(request.Price!.Value), request.Available ?? true, request.CategoryId!.Value), ct);
        if (result is null) throw InvalidInput();
        return Results.Created($"/api/products/{result.Id}", ToProductResponse(result));
    }

    private static async Task<IResult> UpdateProductAsync(Guid id, HttpRequest http, IMenuService menu, CancellationToken ct)
    {
        using var document = await JsonDocument.ParseAsync(http.Body, cancellationToken: ct);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw InvalidInput();
        var root = document.RootElement;
        string? name = null;
        string? description = null;
        var descriptionSpecified = root.TryGetProperty("description", out var descriptionElement);
        decimal? price = null;
        bool? available = null;
        Guid? categoryId = null;
        if (root.TryGetProperty("name", out var nameElement))
        {
            if (nameElement.ValueKind != JsonValueKind.String) throw InvalidInput();
            name = nameElement.GetString();
            if (!ValidName(name, 120)) throw InvalidInput();
        }
        if (descriptionSpecified)
        {
            if (descriptionElement.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) throw InvalidInput();
            description = descriptionElement.ValueKind == JsonValueKind.Null ? null : descriptionElement.GetString();
            if (description?.Length > 500) throw InvalidInput();
        }
        if (root.TryGetProperty("price", out var priceElement))
        {
            if (!priceElement.TryGetDecimal(out var value)) throw InvalidInput();
            price = ValidatePrice(value);
        }
        if (root.TryGetProperty("available", out var availableElement))
        {
            if (availableElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw InvalidInput();
            available = availableElement.GetBoolean();
        }
        if (root.TryGetProperty("categoryId", out var categoryElement))
        {
            if (categoryElement.ValueKind != JsonValueKind.String || !categoryElement.TryGetGuid(out var value)) throw InvalidInput();
            categoryId = value;
        }
        if (name is null && !descriptionSpecified && price is null && available is null && categoryId is null) throw InvalidInput();
        var result = await menu.UpdateProductAsync(id, new ProductChanges(name, description, descriptionSpecified, price, available, categoryId), ct);
        return result is null ? Results.NotFound() : Results.Ok(ToProductResponse(result));
    }

    private static async Task<IResult> DeleteProductAsync(Guid id, IMenuService menu, CancellationToken ct) =>
        await menu.DeleteProductAsync(id, ct) ? Results.NoContent() : Results.NotFound();

    private static void ValidateProduct(ProductRequest? request)
    {
        if (request is null || !ValidName(request.Name, 120) || request.Price is null || request.CategoryId is null
            || (request.Description?.Length > 500)) throw InvalidInput();
        _ = ValidatePrice(request.Price.Value);
    }

    private static decimal ValidatePrice(decimal price)
    {
        if (price > int.MaxValue / 100m) throw new ApiException(422, "Product price exceeds the maximum allowed value.");
        if (!Cardapio.Domain.PriceCents.TryFromReais(price, out _)) throw InvalidInput();
        return price;
    }

    private static void ValidateCategoryName(string? name)
    {
        if (!ValidName(name, 100)) throw InvalidInput();
    }

    private static bool ValidName(string? name, int maxLength) =>
        !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= maxLength;

    private static bool CanManage(HttpContext http) => http.User.IsInRole("OWNER") || http.User.IsInRole("MANAGER");
    private static ApiException InvalidInput() => new(400, "Invalid input.");

    private static bool TryOptionalGuid(string? value, out Guid? result)
    {
        result = null;
        if (value is null) return true;
        if (!Guid.TryParse(value, out var parsed)) return false;
        result = parsed;
        return true;
    }

    private static bool TryOptionalBoolean(string? value, out bool? result)
    {
        result = null;
        if (value is null) return true;
        if (!bool.TryParse(value, out var parsed)) return false;
        result = parsed;
        return true;
    }

    private static bool TryPositiveInteger(string? value, int defaultValue, out int result)
    {
        result = defaultValue;
        if (value is null) return true;
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) && result >= 1;
    }

    private static CategoryResponse ToCategoryResponse(CategoryView category) => new(category.Id, category.Name,
        category.Products.Select(ToProductResponse).ToArray());
    private static ProductResponse ToProductResponse(ProductView product) => new(product.Id, product.Name, product.Description,
        product.Price, product.Available, product.DeletedAt, new(product.CategoryId, product.CategoryName));

    public sealed record CategoryRequest(string? Name);
    public sealed record ProductRequest(string? Name, string? Description, decimal? Price, bool? Available, Guid? CategoryId);
    public sealed record CategoryResponse(Guid Id, string Name, ProductResponse[] Products);
    public sealed record ProductCategory(Guid Id, string Name);
    public sealed record ProductResponse(Guid Id, string Name, string? Description, decimal Price, bool Available,
        DateTimeOffset? DeletedAt, ProductCategory Category);
    public sealed record ProductMeta(int Page, int Limit, int TotalItems, bool HasNextPage);
    public sealed record ProductPageResponse(ProductResponse[] Items, ProductMeta Meta);
}
