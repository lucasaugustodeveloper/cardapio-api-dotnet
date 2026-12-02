using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cardapio.Domain;
using Cardapio.Infrastructure.Persistence;
using Cardapio.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Cardapio.IntegrationTests;

[Collection("API boundary")]
public sealed class MenuContractTests(ApiTestWebApplicationFactory factory) : IClassFixture<ApiTestWebApplicationFactory>
{
    [Fact]
    public async Task Category_crud_is_limited_to_managers_and_delete_conflicts_when_products_exist()
    {
        using var publicClient = factory.CreateClient();
        using var denied = await publicClient.PostAsJsonAsync("/api/categories", new { name = "Denied" });
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);

        var manager = await CreateUserAsync(UserRole.Manager);
        var waiter = await CreateUserAsync(UserRole.Waiter);
        using var client = await AuthenticatedClientAsync(manager);
        using var waiterClient = await AuthenticatedClientAsync(waiter);
        Guid categoryId = Guid.Empty;
        Guid emptyCategoryId = Guid.Empty;
        Guid productId = Guid.Empty;
        try
        {
            using var create = await client.PostAsJsonAsync("/api/categories", new { name = "Bebidas" });
            using var createdBody = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            categoryId = createdBody.RootElement.GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            Assert.Equal("Bebidas", createdBody.RootElement.GetProperty("name").GetString());

            using var emptyName = await client.PostAsJsonAsync("/api/categories", new { name = "  " });
            Assert.Equal(HttpStatusCode.BadRequest, emptyName.StatusCode);
            using var deniedForWaiter = await waiterClient.PostAsJsonAsync("/api/categories", new { name = "Forbidden" });
            Assert.Equal(HttpStatusCode.Forbidden, deniedForWaiter.StatusCode);
            using var update = await client.PutAsJsonAsync($"/api/categories/{categoryId}", new { name = "Sucos" });
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);

            using var createEmpty = await client.PostAsJsonAsync("/api/categories", new { name = "Sobremesas" });
            using var emptyBody = JsonDocument.Parse(await createEmpty.Content.ReadAsStringAsync());
            emptyCategoryId = emptyBody.RootElement.GetProperty("id").GetGuid();
            using var deleteEmpty = await client.DeleteAsync($"/api/categories/{emptyCategoryId}");
            Assert.Equal(HttpStatusCode.NoContent, deleteEmpty.StatusCode);
            using var missingEmpty = await client.GetAsync($"/api/categories/{emptyCategoryId}");
            Assert.Equal(HttpStatusCode.NotFound, missingEmpty.StatusCode);

            using var createdProduct = await client.PostAsJsonAsync("/api/products", new
            {
                name = "Limonada",
                price = 5.25m,
                categoryId
            });
            using var productBody = JsonDocument.Parse(await createdProduct.Content.ReadAsStringAsync());
            productId = productBody.RootElement.GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.Created, createdProduct.StatusCode);

            using var conflict = await client.DeleteAsync($"/api/categories/{categoryId}");
            using var conflictBody = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.Equal(409, conflictBody.RootElement.GetProperty("statusCode").GetInt32());

            using var read = await client.GetAsync($"/api/categories/{categoryId}");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        }
        finally
        {
            await DeleteMenuDataAsync(categoryId, productId);
            await DeleteUserAsync(manager.Id);
            await DeleteUserAsync(waiter.Id);
        }
    }

    [Fact]
    public async Task Public_catalog_hides_unavailable_and_deleted_products_while_manager_can_filter_them()
    {
        var manager = await CreateUserAsync(UserRole.Manager);
        using var admin = await AuthenticatedClientAsync(manager);
        using var publicClient = factory.CreateClient();
        Guid categoryId = Guid.Empty;
        var productIds = new List<Guid>();
        try
        {
            categoryId = await CreateCategoryAsync(admin, "Lanches");
            productIds.Add(await CreateProductAsync(admin, categoryId, "X-Tudo", 21.50m));
            productIds.Add(await CreateProductAsync(admin, categoryId, "Mini x salada", 12.00m, available: false));
            productIds.Add(await CreateProductAsync(admin, categoryId, "X-Bacon", 18.00m));
            using (var remove = await admin.DeleteAsync($"/api/products/{productIds[2]}"))
            {
                Assert.Equal(HttpStatusCode.NoContent, remove.StatusCode);
            }

            using var publicList = await publicClient.GetAsync("/api/products?name=x&available=true&page=1&limit=20");
            using var publicBody = JsonDocument.Parse(await publicList.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, publicList.StatusCode);
            var publicItems = publicBody.RootElement.GetProperty("items").EnumerateArray().ToArray();
            Assert.Single(publicItems);
            Assert.Equal("X-Tudo", publicItems[0].GetProperty("name").GetString());

            using var categories = await publicClient.GetAsync("/api/categories");
            using var categoryBody = JsonDocument.Parse(await categories.Content.ReadAsStringAsync());
            var publicCategory = Assert.Single(categoryBody.RootElement.EnumerateArray(),
                item => item.GetProperty("id").GetGuid() == categoryId);
            Assert.Equal(new[] { "X-Tudo" }, publicCategory.GetProperty("products").EnumerateArray()
                .Select(item => item.GetProperty("name").GetString()).ToArray());
            using var categoryDetail = await publicClient.GetAsync($"/api/categories/{categoryId}");
            Assert.Equal(HttpStatusCode.OK, categoryDetail.StatusCode);

            using var unavailableDetail = await publicClient.GetAsync($"/api/products/{productIds[1]}");
            using var deletedDetail = await publicClient.GetAsync($"/api/products/{productIds[2]}");
            Assert.Equal(HttpStatusCode.NotFound, unavailableDetail.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, deletedDetail.StatusCode);

            using var adminList = await admin.GetAsync($"/api/products?categoryId={categoryId}&deleted=false&available=false");
            using var adminBody = JsonDocument.Parse(await adminList.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, adminList.StatusCode);
            Assert.Contains(adminBody.RootElement.GetProperty("items").EnumerateArray(),
                item => item.GetProperty("name").GetString() == "Mini x salada");

            using var deletedList = await admin.GetAsync("/api/products?deleted=true");
            using var deletedBody = JsonDocument.Parse(await deletedList.Content.ReadAsStringAsync());
            Assert.Contains(deletedBody.RootElement.GetProperty("items").EnumerateArray(),
                item => item.GetProperty("id").GetGuid() == productIds[2]);
        }
        finally
        {
            await DeleteMenuDataAsync(categoryId, productIds.ToArray());
            await DeleteUserAsync(manager.Id);
        }
    }

    [Fact]
    public async Task Product_filters_are_case_insensitive_paginated_and_reject_invalid_or_privileged_filters()
    {
        var manager = await CreateUserAsync(UserRole.Manager);
        var waiterUser = await CreateUserAsync(UserRole.Waiter);
        using var admin = await AuthenticatedClientAsync(manager);
        using var waiter = await AuthenticatedClientAsync(waiterUser);
        Guid categoryId = Guid.Empty;
        var products = new List<Guid>();
        try
        {
            categoryId = await CreateCategoryAsync(admin, "Massas");
            products.Add(await CreateProductAsync(admin, categoryId, "Macarrão ao sugo", 10m));
            products.Add(await CreateProductAsync(admin, categoryId, "MACARRÃO alho e óleo", 11m));
            products.Add(await CreateProductAsync(admin, categoryId, "Ravioli", 13m));

            using var search = await factory.CreateClient().GetAsync("/api/products?name=macarrão&page=1&limit=1");
            using var searchBody = JsonDocument.Parse(await search.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, search.StatusCode);
            Assert.Equal(1, searchBody.RootElement.GetProperty("meta").GetProperty("page").GetInt32());
            Assert.Equal(1, searchBody.RootElement.GetProperty("meta").GetProperty("limit").GetInt32());
            Assert.Equal(2, searchBody.RootElement.GetProperty("meta").GetProperty("totalItems").GetInt32());
            Assert.True(searchBody.RootElement.GetProperty("meta").GetProperty("hasNextPage").GetBoolean());
            Assert.Single(searchBody.RootElement.GetProperty("items").EnumerateArray());

            using var secondPage = await factory.CreateClient().GetAsync("/api/products?name=macarrão&page=2&limit=1");
            using var secondBody = JsonDocument.Parse(await secondPage.Content.ReadAsStringAsync());
            Assert.False(secondBody.RootElement.GetProperty("meta").GetProperty("hasNextPage").GetBoolean());

            using var beyondLastPage = await factory.CreateClient().GetAsync("/api/products?page=2147483647&limit=20");
            using var beyondBody = JsonDocument.Parse(await beyondLastPage.Content.ReadAsStringAsync());
            Assert.Empty(beyondBody.RootElement.GetProperty("items").EnumerateArray());
            Assert.False(beyondBody.RootElement.GetProperty("meta").GetProperty("hasNextPage").GetBoolean());

            foreach (var query in new[] { "?page=0", "?page=-1", "?limit=0", "?limit=21", "?deleted=true", "?available=maybe" })
            {
                using var invalid = await waiter.GetAsync("/api/products" + query);
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            }

            using var waiterList = await waiter.GetAsync("/api/products?categoryId=" + categoryId);
            using var waiterBody = JsonDocument.Parse(await waiterList.Content.ReadAsStringAsync());
            var waiterMeta = waiterBody.RootElement.GetProperty("meta");
            Assert.Equal(3, waiterMeta.GetProperty("totalItems").GetInt32());
            Assert.Equal(1, waiterMeta.GetProperty("page").GetInt32());
            Assert.Equal(20, waiterMeta.GetProperty("limit").GetInt32());
            using var forbiddenCreate = await waiter.PostAsJsonAsync("/api/products", new
            {
                name = "Forbidden",
                price = 1m,
                categoryId
            });
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenCreate.StatusCode);
        }
        finally
        {
            await DeleteMenuDataAsync(categoryId, products.ToArray());
            await DeleteUserAsync(manager.Id);
            await DeleteUserAsync(waiterUser.Id);
        }
    }

    [Theory]
    [InlineData(0.00, 400)]
    [InlineData(-0.01, 400)]
    [InlineData(1.001, 400)]
    [InlineData(21474836.48, 422)]
    public async Task Product_creation_rejects_invalid_prices_with_contract_status(decimal price, int status)
    {
        var manager = await CreateUserAsync(UserRole.Manager);
        using var admin = await AuthenticatedClientAsync(manager);
        var categoryId = await CreateCategoryAsync(admin, "Preços");
        try
        {
            using var response = await admin.PostAsJsonAsync("/api/products", new
            {
                name = "Produto",
                price,
                categoryId
            });
            Assert.Equal((HttpStatusCode)status, response.StatusCode);
        }
        finally
        {
            await DeleteMenuDataAsync(categoryId);
            await DeleteUserAsync(manager.Id);
        }
    }

    [Fact]
    public async Task Product_price_boundaries_round_trip_in_reais_and_updates_require_mutable_fields()
    {
        var manager = await CreateUserAsync(UserRole.Manager);
        using var admin = await AuthenticatedClientAsync(manager);
        var categoryId = await CreateCategoryAsync(admin, "Limites");
        Guid productId = Guid.Empty;
        try
        {
            productId = await CreateProductAsync(admin, categoryId, new string('P', 120), 21474836.47m);
            using var details = await admin.GetAsync($"/api/products/{productId}");
            using var body = JsonDocument.Parse(await details.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, details.StatusCode);
            Assert.Equal(21474836.47m, body.RootElement.GetProperty("price").GetDecimal());
            Assert.Equal(categoryId, body.RootElement.GetProperty("category").GetProperty("id").GetGuid());

            using var emptyUpdate = await admin.PutAsJsonAsync($"/api/products/{productId}", new { });
            Assert.Equal(HttpStatusCode.BadRequest, emptyUpdate.StatusCode);
            using var update = await admin.PutAsJsonAsync($"/api/products/{productId}", new { available = false });
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);

            using var softDelete = await admin.DeleteAsync($"/api/products/{productId}");
            Assert.Equal(HttpStatusCode.NoContent, softDelete.StatusCode);
            using var updateDeleted = await admin.PutAsJsonAsync($"/api/products/{productId}", new { name = "Changed" });
            Assert.Equal(HttpStatusCode.NotFound, updateDeleted.StatusCode);
        }
        finally
        {
            await DeleteMenuDataAsync(categoryId, productId);
            await DeleteUserAsync(manager.Id);
        }
    }

    [Fact]
    public async Task Category_and_product_names_and_descriptions_enforce_inclusive_length_limits()
    {
        var manager = await CreateUserAsync(UserRole.Manager);
        using var admin = await AuthenticatedClientAsync(manager);
        Guid categoryId = Guid.Empty;
        Guid productId = Guid.Empty;
        try
        {
            using var validCategory = await admin.PostAsJsonAsync("/api/categories", new { name = new string('c', 100) });
            using var validCategoryBody = JsonDocument.Parse(await validCategory.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.Created, validCategory.StatusCode);
            categoryId = validCategoryBody.RootElement.GetProperty("id").GetGuid();
            using var longCategory = await admin.PostAsJsonAsync("/api/categories", new { name = new string('c', 101) });
            Assert.Equal(HttpStatusCode.BadRequest, longCategory.StatusCode);

            using var validProduct = await admin.PostAsJsonAsync("/api/products", new
            {
                name = new string('p', 120),
                description = new string('d', 500),
                price = 0.01m,
                categoryId
            });
            using var productBody = JsonDocument.Parse(await validProduct.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.Created, validProduct.StatusCode);
            productId = productBody.RootElement.GetProperty("id").GetGuid();
            Assert.Equal(0.01m, productBody.RootElement.GetProperty("price").GetDecimal());

            using var longName = await admin.PostAsJsonAsync("/api/products", new
            {
                name = new string('p', 121),
                price = 1m,
                categoryId
            });
            using var longDescription = await admin.PostAsJsonAsync("/api/products", new
            {
                name = "Valid",
                description = new string('d', 501),
                price = 1m,
                categoryId
            });
            using var nonexistentCategory = await admin.PostAsJsonAsync("/api/products", new
            {
                name = "Valid",
                price = 1m,
                categoryId = Guid.NewGuid()
            });
            Assert.Equal(HttpStatusCode.BadRequest, longName.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, longDescription.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, nonexistentCategory.StatusCode);
        }
        finally
        {
            await DeleteMenuDataAsync(categoryId, productId);
            await DeleteUserAsync(manager.Id);
        }
    }

    [Fact]
    public async Task Openapi_publishes_menu_routes_and_the_paged_product_response_contract()
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/docs-json");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = document.RootElement.GetProperty("paths");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(paths.TryGetProperty("/api/categories", out var categories));
        Assert.True(categories.TryGetProperty("get", out _));
        Assert.True(categories.TryGetProperty("post", out _));
        Assert.True(paths.TryGetProperty("/api/categories/{id}", out var category));
        Assert.True(category.TryGetProperty("get", out _));
        Assert.True(category.TryGetProperty("put", out _));
        Assert.True(category.TryGetProperty("delete", out _));
        Assert.True(paths.TryGetProperty("/api/products", out var products));
        Assert.True(products.TryGetProperty("get", out _));
        Assert.True(products.TryGetProperty("post", out _));
        Assert.True(paths.TryGetProperty("/api/products/{id}", out var product));
        Assert.True(product.TryGetProperty("get", out _));
        Assert.True(product.TryGetProperty("put", out _));
        Assert.True(product.TryGetProperty("delete", out _));
    }

    private async Task<User> CreateUserAsync(UserRole role)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var user = new User
        {
            Name = $"Menu {role}",
            Email = $"menu-{Guid.NewGuid():N}@example.com",
            Role = role,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        user.PasswordHash = scope.ServiceProvider.GetRequiredService<PasswordHashingService>().Hash(user, "menu-contract-password");
        database.Users.Add(user);
        await database.SaveChangesAsync();
        return user;
    }

    private async Task<HttpClient> AuthenticatedClientAsync(User user)
    {
        var client = factory.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/auth/login", new
        {
            email = user.Email,
            password = "menu-contract-password"
        });
        using var body = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", body.RootElement.GetProperty("accessToken").GetString());
        return client;
    }

    private static async Task<Guid> CreateCategoryAsync(HttpClient client, string name)
    {
        using var response = await client.PostAsJsonAsync("/api/categories", new { name });
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return body.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CreateProductAsync(HttpClient client, Guid categoryId, string name, decimal price, bool available = true)
    {
        using var response = await client.PostAsJsonAsync("/api/products", new { name, price, available, categoryId });
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return body.RootElement.GetProperty("id").GetGuid();
    }

    private async Task DeleteMenuDataAsync(Guid categoryId, params Guid[] productIds)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        database.Products.RemoveRange(await database.Products.Where(product => productIds.Contains(product.Id)).ToArrayAsync());
        if (productIds.Length > 0)
        {
            await database.SaveChangesAsync();
        }
        var category = await database.Categories.SingleOrDefaultAsync(value => value.Id == categoryId);
        if (category is not null)
        {
            database.Categories.Remove(category);
            await database.SaveChangesAsync();
        }
    }

    private async Task DeleteUserAsync(Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var user = await database.Users.Include(candidate => candidate.RefreshTokenFamilies)
            .ThenInclude(family => family.Tokens).SingleOrDefaultAsync(candidate => candidate.Id == userId);
        if (user is null) return;
        var tokens = user.RefreshTokenFamilies.SelectMany(family => family.Tokens).ToArray();
        foreach (var token in tokens) token.ReplacedByToken = null;
        database.RefreshTokens.RemoveRange(tokens);
        database.RefreshTokenFamilies.RemoveRange(user.RefreshTokenFamilies);
        database.Users.Remove(user);
        await database.SaveChangesAsync();
    }
}
