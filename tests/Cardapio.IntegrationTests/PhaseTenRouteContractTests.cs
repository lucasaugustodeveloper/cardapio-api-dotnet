using System.Net;
using System.Text.Json;
using Xunit;

namespace Cardapio.IntegrationTests;

[Collection("API boundary")]
public sealed class PhaseTenRouteContractTests : IClassFixture<ApiTestWebApplicationFactory>
{
    private readonly ApiTestWebApplicationFactory _factory;

    public PhaseTenRouteContractTests(ApiTestWebApplicationFactory factory) => _factory = factory;

    // Explicit inventory from docs/CARDAPIO_API_PROJECT.md, section 6.
    private const string ApprovedRoutes = """
        GET /api
        GET /api/health
        POST /api/auth/login
        POST /api/auth/refresh
        POST /api/auth/logout
        GET /api/team-members
        POST /api/team-members
        GET /api/categories
        GET /api/categories/{id}
        POST /api/categories
        PUT /api/categories/{id}
        DELETE /api/categories/{id}
        GET /api/products
        GET /api/products/{id}
        POST /api/products
        PUT /api/products/{id}
        DELETE /api/products/{id}
        POST /api/orders
        GET /api/orders/{id}/tracking
        POST /api/orders/{id}/participant-cancellation
        GET /api/orders
        GET /api/orders/{id}
        PATCH /api/orders/{id}/status
        GET /api/orders/summary
        GET /api/orders/approvals/summary
        GET /api/tables/resolve/{token}
        GET /api/tables
        POST /api/tables
        PATCH /api/tables/{id}/deactivate
        PATCH /api/tables/{id}/qr-token
        DELETE /api/tables/{id}
        POST /api/table-order-sessions
        GET /api/table-order-sessions/{sessionId}
        POST /api/table-order-sessions/{sessionId}/items
        PUT /api/table-order-sessions/{sessionId}/participants/me/observation
        DELETE /api/table-order-sessions/{sessionId}/items/{itemId}
        POST /api/table-order-sessions/{sessionId}/leave
        POST /api/table-order-sessions/{sessionId}/orders
        POST /api/table-order-sessions/{sessionId}/confirm
        GET /api/table-order-sessions/{sessionId}/account
        POST /api/table-order-sessions/{sessionId}/close-request
        GET /api/tables/account-close-requests
        GET /api/tables/{tableId}/account
        POST /api/tables/{tableId}/account/close
        GET /api/tables/{tableId}/orders
        POST /api/tables/{tableId}/orders/send-to-kitchen
        POST /api/tables/{tableId}/orders/cancel
        """;

    [Fact]
    public async Task Openapi_paths_and_methods_match_the_approved_api_inventory()
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync("/docs-json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        var actual = document.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject()
                .Select(method => $"{method.Name.ToUpperInvariant()} {path.Name}"))
            .Order(StringComparer.Ordinal)
            .ToArray();
        var expected = ApprovedRoutes.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/health")]
    [InlineData("/mesa/any-token")]
    [InlineData("/weatherforecast")]
    public async Task Paths_outside_the_api_contract_return_not_found(string path)
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("/api", "name,version,message")]
    [InlineData("/api/health", "status")]
    public async Task Public_foundation_responses_have_exact_documented_fields(string path, string fieldList)
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync(path);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(fieldList.Split(','), body.RootElement.EnumerateObject().Select(field => field.Name));
        if (path == "/api/health") Assert.Equal("ok", body.RootElement.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("/api/team-members")]
    [InlineData("/api/orders")]
    [InlineData("/api/tables")]
    [InlineData("/api/tables/account-close-requests")]
    public async Task Protected_collections_reject_missing_bearer_with_standard_error_envelope(string path)
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync(path);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(401, body.RootElement.GetProperty("statusCode").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("message").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("error").GetString()));
        Assert.False(body.RootElement.TryGetProperty("accessToken", out _));
    }
}
