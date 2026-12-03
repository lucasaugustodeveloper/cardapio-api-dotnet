using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cardapio.Application.Security;
using Cardapio.Domain;
using Cardapio.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Cardapio.IntegrationTests;

[Collection("API boundary")]
public sealed class PhaseNineContractTests : IDisposable
{
    private readonly ApiTestWebApplicationFactory _factory = new();

    [Fact]
    public async Task Development_seed_is_repeatable_and_persists_only_token_hashes()
    {
        await RunDemoSeedAsync(_factory);
        var first = await ReadDemoSnapshotAsync(_factory);

        await RunDemoSeedAsync(_factory);
        var second = await ReadDemoSnapshotAsync(_factory);

        Assert.Equal(first, second);
        Assert.Equal(1, second.OwnerCount);
        Assert.Equal(1, second.CategoryCount);
        Assert.Equal(1, second.ProductCount);
        Assert.Equal(1, second.TableCount);
        Assert.Equal(1, second.AccountCount);
        Assert.Equal(1, second.SessionCount);
        Assert.Equal(1, second.ParticipantCount);
        Assert.Equal(1, second.OrderCount);
        Assert.NotEqual("mesa-demo-token-2026", second.TableTokenHash);
        Assert.NotEqual("participante-demo-token-2026", second.ParticipantTokenHash);
        Assert.NotEqual("pedido-demo-token-2026", second.TrackingTokenHash);
        Assert.Equal(64, second.TableTokenHash.Length);
        Assert.Equal(64, second.ParticipantTokenHash.Length);
        Assert.Equal(64, second.TrackingTokenHash.Length);
        using var scope = _factory.Services.CreateScope();
        var tokens = scope.ServiceProvider.GetRequiredService<IOpaqueTokenService>();
        Assert.Equal(tokens.Hash("mesa-demo-token-2026"), second.TableTokenHash);
        Assert.Equal(tokens.Hash("participante-demo-token-2026"), second.ParticipantTokenHash);
        Assert.Equal(tokens.Hash("pedido-demo-token-2026"), second.TrackingTokenHash);
    }

    [Fact]
    public async Task Development_seed_creates_documented_demo_identity_and_complete_table_order_flow()
    {
        await RunDemoSeedAsync(_factory);
        using var client = _factory.CreateClient();

        using var login = await client.PostAsJsonAsync("/api/auth/login", new
        {
            email = "admin@example.com",
            password = "CardapioDemo2026!"
        });
        using var loginBody = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal("OWNER", loginBody.RootElement.GetProperty("role").GetString());
        Assert.True(loginBody.RootElement.GetProperty("accessToken").GetString()?.Length > 0);

        using var waiterLogin = await client.PostAsJsonAsync("/api/auth/login", new
        {
            email = "garcom@example.com",
            password = "CardapioGarcom2026!"
        });
        using var waiterLoginBody = JsonDocument.Parse(await waiterLogin.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, waiterLogin.StatusCode);
        Assert.Equal("WAITER", waiterLoginBody.RootElement.GetProperty("role").GetString());

        using var table = await client.GetAsync("/api/tables/resolve/mesa-demo-token-2026");
        using var tableBody = JsonDocument.Parse(await table.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, table.StatusCode);
        Assert.Equal("Mesa Demo", tableBody.RootElement.GetProperty("label").GetString());

        using var session = await client.PostAsJsonAsync("/api/table-order-sessions", new
        {
            tableToken = "mesa-demo-token-2026",
            name = "Cliente de teste"
        });
        using var sessionBody = JsonDocument.Parse(await session.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, session.StatusCode);
        var participantToken = sessionBody.RootElement.GetProperty("participantToken").GetString();
        Assert.False(string.IsNullOrWhiteSpace(participantToken));
        var createdSessionId = sessionBody.RootElement.GetProperty("sessionId").GetGuid();
        using var readSession = new HttpRequestMessage(HttpMethod.Get, $"/api/table-order-sessions/{createdSessionId}");
        readSession.Headers.Add("X-Table-Participant-Token", participantToken);
        using var readSessionResponse = await client.SendAsync(readSession);
        Assert.Equal(HttpStatusCode.OK, readSessionResponse.StatusCode);

        using var scope = _factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var demoOrderId = Guid.Parse("80000000-0000-4000-8000-000000000001");
        var tracking = new HttpRequestMessage(HttpMethod.Get, $"/api/orders/{demoOrderId}/tracking");
        tracking.Headers.Add("X-Order-Tracking-Token", "pedido-demo-token-2026");
        using var orderResponse = await client.SendAsync(tracking);
        using var orderBody = JsonDocument.Parse(await orderResponse.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, orderResponse.StatusCode);
        Assert.Equal("PENDING_WAITRESS", orderBody.RootElement.GetProperty("status").GetString());
        Assert.True(orderBody.RootElement.GetProperty("totalCents").GetInt32() > 0);
        Assert.False(orderBody.RootElement.TryGetProperty("trackingToken", out _));
        var orderLine = orderBody.RootElement.GetProperty("items")[0];
        Assert.Equal("Prato Demo", orderLine.GetProperty("productName").GetString());
        Assert.Equal(1250, orderLine.GetProperty("unitPriceCents").GetInt32());
        Assert.Equal(1250, orderLine.GetProperty("lineTotalCents").GetInt32());
        Assert.Equal(1, await database.Orders.CountAsync(order => order.Id == demoOrderId));
        Assert.Equal(OrderStatus.PendingWaitress,
            await database.Orders.Where(order => order.Id == demoOrderId).Select(order => order.Status).SingleAsync());
        Assert.Equal(1, await database.OrderItems.CountAsync(item => item.OrderId == demoOrderId));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task Non_development_environment_refuses_demo_seed_execution(string environmentName)
    {
        using var productionFactory = new ApiTestWebApplicationFactory { EnvironmentName = environmentName };

        using var scope = productionFactory.Services.CreateScope();
        var seeder = scope.ServiceProvider.GetRequiredService<DevelopmentDemoSeeder>();
        var exception = await Record.ExceptionAsync(() => seeder.SeedAsync(productionFactory.EnvironmentName));

        Assert.IsType<InvalidOperationException>(exception);
        Assert.Contains("Development", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Openapi_publishes_credential_schemes_and_applies_them_to_matching_operations()
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync("/docs-json");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(root.TryGetProperty("components", out var components), root.ToString());
        Assert.True(components.TryGetProperty("securitySchemes", out var schemes), root.ToString());

        Assert.Equal("http", schemes.GetProperty("Bearer").GetProperty("type").GetString());
        Assert.Equal("bearer", schemes.GetProperty("Bearer").GetProperty("scheme").GetString());
        Assert.Equal("apiKey", schemes.GetProperty("RefreshCookie").GetProperty("type").GetString());
        Assert.Equal("cookie", schemes.GetProperty("RefreshCookie").GetProperty("in").GetString());
        Assert.Equal("refresh_token", schemes.GetProperty("RefreshCookie").GetProperty("name").GetString());
        Assert.Equal("X-Table-Participant-Token", schemes.GetProperty("TableParticipantToken").GetProperty("name").GetString());
        Assert.Equal("X-Order-Tracking-Token", schemes.GetProperty("OrderTrackingToken").GetProperty("name").GetString());

        var paths = root.GetProperty("paths");
        AssertOperationSecurity(paths, "/api/products", "get", "");
        AssertOperationSecurity(paths, "/api/orders", "post", "");
        AssertOperationSecurity(paths, "/api/products", "post", "Bearer");
        AssertOperationSecurity(paths, "/api/team-members", "get", "Bearer");
        AssertOperationSecurity(paths, "/api/team-members", "post", "Bearer");
        AssertOperationSecurity(paths, "/api/orders", "get", "Bearer");
        AssertOperationSecurity(paths, "/api/orders/summary", "get", "Bearer");
        AssertOperationSecurity(paths, "/api/orders/{id}/status", "patch", "Bearer");
        AssertOperationSecurity(paths, "/api/auth/refresh", "post", "RefreshCookie");
        AssertOperationSecurity(paths, "/api/tables", "post", "Bearer");
        AssertOperationSecurity(paths, "/api/tables/account-close-requests", "get", "Bearer");
        AssertOperationSecurity(paths, "/api/tables/{tableId}/account/close", "post", "Bearer");
        AssertOperationSecurity(paths, "/api/table-order-sessions/{sessionId}", "get", "TableParticipantToken");
        AssertOperationSecurity(paths, "/api/orders/{id}/tracking", "get", "OrderTrackingToken");
        AssertOperationSecurity(paths, "/api/orders/{id}/participant-cancellation", "post", "TableParticipantToken");
        AssertRequiredHeader(paths.GetProperty("/api/auth/refresh").GetProperty("post"), "Origin");
        AssertRequiredHeader(paths.GetProperty("/api/auth/logout").GetProperty("post"), "Origin");

        var resolve = paths.GetProperty("/api/tables/resolve/{token}").GetProperty("get");
        Assert.Contains(resolve.GetProperty("parameters").EnumerateArray(), parameter =>
            parameter.GetProperty("name").GetString() == "token"
            && parameter.GetProperty("in").GetString() == "path"
            && parameter.GetProperty("description").GetString()!.Contains("QR", StringComparison.OrdinalIgnoreCase));
    }

    private static void AssertOperationSecurity(JsonElement paths, string path, string method, string expectedScheme)
    {
        var operation = paths.GetProperty(path).GetProperty(method);
        if (expectedScheme.Length == 0)
        {
            Assert.False(operation.TryGetProperty("security", out _));
            return;
        }

        Assert.Contains(operation.GetProperty("security").EnumerateArray(), security =>
            security.EnumerateObject().Any(requirement => requirement.Name == expectedScheme));
    }

    private static void AssertRequiredHeader(JsonElement operation, string name)
    {
        Assert.Contains(operation.GetProperty("parameters").EnumerateArray(), parameter =>
            parameter.GetProperty("name").GetString() == name
            && parameter.GetProperty("in").GetString() == "header"
            && parameter.GetProperty("required").GetBoolean());
    }

    private static async Task RunDemoSeedAsync(ApiTestWebApplicationFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<DevelopmentDemoSeeder>()
            .SeedAsync(factory.EnvironmentName);
    }

    private static async Task<DemoSnapshot> ReadDemoSnapshotAsync(ApiTestWebApplicationFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var owner = await database.Users.SingleAsync(user => user.Email == "admin@example.com");
        var category = await database.Categories.SingleAsync(row => row.Name == "Demonstração");
        var product = await database.Products.SingleAsync(row => row.Name == "Prato Demo");
        var table = await database.DiningTables.SingleAsync(row => row.Label == "Mesa Demo");
        var account = await database.TableAccounts.SingleAsync(row => row.DiningTableId == table.Id);
        var session = await database.TableOrderSessions.SingleAsync(row => row.TableAccountId == account.Id);
        var participant = await database.TableOrderParticipants.SingleAsync(row => row.Id == Guid.Parse("96000000-0000-4000-8000-000000000001"));
        var order = await database.Orders.Include(row => row.Items)
            .SingleAsync(row => row.Id == Guid.Parse("80000000-0000-4000-8000-000000000001"));
        return new DemoSnapshot(
            await database.Users.CountAsync(user => user.Email == "admin@example.com"),
            await database.Categories.CountAsync(row => row.Id == category.Id),
            await database.Products.CountAsync(row => row.Id == product.Id),
            await database.DiningTables.CountAsync(row => row.Id == table.Id),
            await database.TableAccounts.CountAsync(row => row.Id == account.Id),
            await database.TableOrderSessions.CountAsync(row => row.Id == session.Id),
            await database.TableOrderParticipants.CountAsync(row => row.Id == participant.Id),
            await database.Orders.CountAsync(row => row.Id == order.Id),
            table.QrTokenHash,
            participant.TokenHash,
            order.TrackingTokenHash!);
    }

    public void Dispose() => _factory.Dispose();

    private sealed record DemoSnapshot(
        int OwnerCount,
        int CategoryCount,
        int ProductCount,
        int TableCount,
        int AccountCount,
        int SessionCount,
        int ParticipantCount,
        int OrderCount,
        string TableTokenHash,
        string ParticipantTokenHash,
        string TrackingTokenHash);
}
