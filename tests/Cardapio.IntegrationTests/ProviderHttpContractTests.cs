using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cardapio.Domain;
using Cardapio.Infrastructure.Persistence;
using Cardapio.Infrastructure.PostgreSql.Persistence;
using Cardapio.Infrastructure.Security;
using Cardapio.Application.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Cardapio.IntegrationTests;

[Collection("PostgreSQL integration")]
public sealed class ProviderHttpContractTests(PostgreSqlIdentityDatabaseFixture fixture)
    : IClassFixture<PostgreSqlIdentityDatabaseFixture>
{
    [Theory]
    [InlineData(PersistenceProvider.SqlServer)]
    [InlineData(PersistenceProvider.PostgreSql)]
    public async Task Public_menu_order_and_tracking_contract_is_identical(PersistenceProvider provider)
    {
        Assert.NotNull(fixture);
        using var factory = new ProviderContractWebApplicationFactory(provider);
        using var client = factory.CreateClient();
        var category = new Category { Name = $"HTTP {Guid.NewGuid():N}", CreatedAt = DateTimeOffset.UtcNow };
        var product = new Product
        {
            CategoryId = category.Id,
            Name = "Provider contract product",
            PriceCents = 1234,
            Available = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        Guid? orderId = null;
        try
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var database = GetDatabase(scope.ServiceProvider, provider);
                database.Set<Category>().Add(category);
                database.Set<Product>().Add(product);
                await database.SaveChangesAsync();
            }

            using (var menuResponse = await client.GetAsync($"/api/products?categoryId={category.Id}&name=CONTRACT"))
            {
                Assert.Equal(HttpStatusCode.OK, menuResponse.StatusCode);
                using var menu = JsonDocument.Parse(await menuResponse.Content.ReadAsStringAsync());
                var item = Assert.Single(menu.RootElement.GetProperty("items").EnumerateArray());
                Assert.Equal(product.Id, item.GetProperty("id").GetGuid());
                Assert.Equal(12.34m, item.GetProperty("price").GetDecimal());
            }

            using var created = await client.PostAsJsonAsync("/api/orders", new
            {
                customerName = "HTTP contract",
                items = new[] { new { productId = product.Id, quantity = 2 } }
            });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            orderId = body.RootElement.GetProperty("id").GetGuid();
            var trackingToken = body.RootElement.GetProperty("trackingToken").GetString();
            Assert.False(string.IsNullOrWhiteSpace(trackingToken));
            Assert.Equal(2468, body.RootElement.GetProperty("totalCents").GetInt32());

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var database = GetDatabase(scope.ServiceProvider, provider);
                var stored = await database.Set<Product>().SingleAsync(value => value.Id == product.Id);
                stored.Name = "Changed later";
                stored.PriceCents = 4567;
                await database.SaveChangesAsync();
            }

            using (var noToken = await client.GetAsync($"/api/orders/{orderId}/tracking"))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, noToken.StatusCode);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/orders/{orderId}/tracking");
            request.Headers.Add("X-Order-Tracking-Token", trackingToken);
            using var tracked = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, tracked.StatusCode);
            using var tracking = JsonDocument.Parse(await tracked.Content.ReadAsStringAsync());
            Assert.Equal(2468, tracking.RootElement.GetProperty("totalCents").GetInt32());
            var line = Assert.Single(tracking.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal("Provider contract product", line.GetProperty("productName").GetString());
            Assert.Equal(1234, line.GetProperty("unitPriceCents").GetInt32());
            Assert.False(tracking.RootElement.TryGetProperty("trackingToken", out _));
        }
        finally
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var database = GetDatabase(scope.ServiceProvider, provider);
            if (orderId is Guid id)
            {
                await database.Set<OrderItem>().Where(value => value.OrderId == id).ExecuteDeleteAsync();
                await database.Set<Order>().Where(value => value.Id == id).ExecuteDeleteAsync();
            }
            await database.Set<Product>().Where(value => value.Id == product.Id).ExecuteDeleteAsync();
            await database.Set<Category>().Where(value => value.Id == category.Id).ExecuteDeleteAsync();
        }
    }

    [Theory]
    [InlineData(PersistenceProvider.SqlServer)]
    [InlineData(PersistenceProvider.PostgreSql)]
    public async Task Login_refresh_and_replay_contract_is_identical(PersistenceProvider provider)
    {
        Assert.NotNull(fixture);
        using var factory = new ProviderContractWebApplicationFactory(provider);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var user = new User
        {
            Name = "Provider auth contract",
            Email = $"provider-auth-{Guid.NewGuid():N}@example.com",
            Role = UserRole.Waiter,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        try
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var database = GetDatabase(scope.ServiceProvider, provider);
                user.PasswordHash = scope.ServiceProvider.GetRequiredService<PasswordHashingService>()
                    .Hash(user, "provider-test-password");
                database.Set<User>().Add(user);
                await database.SaveChangesAsync();
            }

            using var login = await client.PostAsJsonAsync("/api/auth/login", new
            {
                email = user.Email,
                password = "provider-test-password"
            });
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            var originalCookie = ReadCookie(login);
            Assert.StartsWith("refresh_token=", originalCookie, StringComparison.Ordinal);

            using var refresh = await SendRefreshAsync(client, originalCookie);
            Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
            var replacementCookie = ReadCookie(refresh);
            Assert.NotEqual(originalCookie, replacementCookie);

            using var replay = await SendRefreshAsync(client, originalCookie);
            Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
            using var revoked = await SendRefreshAsync(client, replacementCookie);
            Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        }
        finally
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var database = GetDatabase(scope.ServiceProvider, provider);
            var familyIds = await database.Set<RefreshTokenFamily>().Where(value => value.UserId == user.Id)
                .Select(value => value.Id).ToArrayAsync();
            await database.Set<RefreshToken>().Where(value => familyIds.Contains(value.FamilyId))
                .ExecuteUpdateAsync(setters => setters.SetProperty(value => value.ReplacedByTokenId, (Guid?)null));
            await database.Set<RefreshToken>().Where(value => familyIds.Contains(value.FamilyId)).ExecuteDeleteAsync();
            await database.Set<RefreshTokenFamily>().Where(value => value.UserId == user.Id).ExecuteDeleteAsync();
            await database.Set<User>().Where(value => value.Id == user.Id).ExecuteDeleteAsync();
        }
    }

    [Theory]
    [InlineData(PersistenceProvider.SqlServer)]
    [InlineData(PersistenceProvider.PostgreSql)]
    public async Task Participant_basket_and_close_request_contract_is_identical(PersistenceProvider provider)
    {
        Assert.NotNull(fixture);
        using var factory = new ProviderContractWebApplicationFactory(provider);
        using var client = factory.CreateClient();
        var tableToken = $"qr-{Guid.NewGuid():N}";
        var table = new DiningTable
        {
            Label = $"HTTP table {Guid.NewGuid():N}",
            QrTokenHash = factory.Services.GetRequiredService<IOpaqueTokenService>().Hash(tableToken),
            CreatedAt = DateTimeOffset.UtcNow
        };
        var category = new Category { Name = $"HTTP table {Guid.NewGuid():N}", CreatedAt = DateTimeOffset.UtcNow };
        var product = new Product
        {
            CategoryId = category.Id,
            Name = "Basket product",
            PriceCents = 1234,
            Available = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        try
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var database = GetDatabase(scope.ServiceProvider, provider);
                database.Set<DiningTable>().Add(table);
                database.Set<Category>().Add(category);
                database.Set<Product>().Add(product);
                await database.SaveChangesAsync();
            }

            using var joined = await client.PostAsJsonAsync("/api/table-order-sessions", new
            {
                tableToken,
                name = "Alice"
            });
            Assert.Equal(HttpStatusCode.Created, joined.StatusCode);
            using var join = JsonDocument.Parse(await joined.Content.ReadAsStringAsync());
            var sessionId = join.RootElement.GetProperty("sessionId").GetGuid();
            var participantToken = join.RootElement.GetProperty("participantToken").GetString()!;
            Assert.Equal(1, join.RootElement.GetProperty("revision").GetInt32());

            using (var noToken = await client.GetAsync($"/api/table-order-sessions/{sessionId}"))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, noToken.StatusCode);
            }

            using var addRequest = new HttpRequestMessage(HttpMethod.Post,
                $"/api/table-order-sessions/{sessionId}/items")
            {
                Content = JsonContent.Create(new { productId = product.Id, quantity = 2 })
            };
            addRequest.Headers.Add("X-Table-Participant-Token", participantToken);
            addRequest.Headers.Add("If-Match", "\"1\"");
            using var added = await client.SendAsync(addRequest);
            Assert.Equal(HttpStatusCode.OK, added.StatusCode);
            using var addBody = JsonDocument.Parse(await added.Content.ReadAsStringAsync());
            Assert.Equal(2, addBody.RootElement.GetProperty("session").GetProperty("revision").GetInt32());

            using var staleRequest = new HttpRequestMessage(HttpMethod.Post,
                $"/api/table-order-sessions/{sessionId}/items")
            {
                Content = JsonContent.Create(new { productId = product.Id, quantity = 2 })
            };
            staleRequest.Headers.Add("X-Table-Participant-Token", participantToken);
            staleRequest.Headers.Add("If-Match", "\"1\"");
            using var stale = await client.SendAsync(staleRequest);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

            using var submitRequest = new HttpRequestMessage(HttpMethod.Post,
                $"/api/table-order-sessions/{sessionId}/orders");
            submitRequest.Headers.Add("X-Table-Participant-Token", participantToken);
            using var submitted = await client.SendAsync(submitRequest);
            Assert.Equal(HttpStatusCode.Created, submitted.StatusCode);
            using var submittedBody = JsonDocument.Parse(await submitted.Content.ReadAsStringAsync());
            Assert.Equal(2468, submittedBody.RootElement.GetProperty("totalCents").GetInt32());

            using var closeRequest = new HttpRequestMessage(HttpMethod.Post,
                $"/api/table-order-sessions/{sessionId}/close-request");
            closeRequest.Headers.Add("X-Table-Participant-Token", participantToken);
            using var requested = await client.SendAsync(closeRequest);
            Assert.Equal(HttpStatusCode.OK, requested.StatusCode);
            using var accountBody = JsonDocument.Parse(await requested.Content.ReadAsStringAsync());
            Assert.Equal("CLOSE_REQUESTED", accountBody.RootElement.GetProperty("status").GetString());
            Assert.Equal(2468, accountBody.RootElement.GetProperty("totalCents").GetInt64());
        }
        finally
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var database = GetDatabase(scope.ServiceProvider, provider);
            var sessionIds = await database.Set<TableOrderSession>().Where(value => value.DiningTableId == table.Id)
                .Select(value => value.Id).ToArrayAsync();
            var participantIds = await database.Set<TableOrderParticipant>()
                .Where(value => sessionIds.Contains(value.SessionId)).Select(value => value.Id).ToArrayAsync();
            await database.Set<OrderItem>().Where(value => value.Order.DiningTableId == table.Id).ExecuteDeleteAsync();
            await database.Set<Order>().Where(value => value.DiningTableId == table.Id).ExecuteDeleteAsync();
            await database.Set<TableOrderItem>().Where(value => participantIds.Contains(value.ParticipantId)).ExecuteDeleteAsync();
            await database.Set<TableOrderParticipant>().Where(value => sessionIds.Contains(value.SessionId)).ExecuteDeleteAsync();
            await database.Set<TableOrderSession>().Where(value => value.DiningTableId == table.Id).ExecuteDeleteAsync();
            await database.Set<TableAccount>().Where(value => value.DiningTableId == table.Id).ExecuteDeleteAsync();
            await database.Set<DiningTable>().Where(value => value.Id == table.Id).ExecuteDeleteAsync();
            await database.Set<Product>().Where(value => value.Id == product.Id).ExecuteDeleteAsync();
            await database.Set<Category>().Where(value => value.Id == category.Id).ExecuteDeleteAsync();
        }
    }

    [Theory]
    [InlineData(PersistenceProvider.SqlServer)]
    [InlineData(PersistenceProvider.PostgreSql)]
    public async Task Waiter_batch_and_account_close_contract_is_identical(PersistenceProvider provider)
    {
        Assert.NotNull(fixture);
        using var factory = new ProviderContractWebApplicationFactory(provider);
        using var client = factory.CreateClient();
        var now = DateTimeOffset.UtcNow;
        var user = new User
        {
            Name = "Waiter provider contract",
            Email = $"waiter-provider-{Guid.NewGuid():N}@example.com",
            Role = UserRole.Waiter,
            IsActive = true,
            CreatedAt = now
        };
        var table = new DiningTable
        {
            Label = $"Waiter table {Guid.NewGuid():N}",
            QrTokenHash = new OpaqueTokenService().Hash($"qr-{Guid.NewGuid():N}"),
            CreatedAt = now
        };
        var account = new TableAccount
        {
            DiningTable = table,
            Status = TableAccountStatus.CloseRequested,
            OpenedAt = now,
            CloseRequestedAt = now
        };
        var session = new TableOrderSession
        {
            DiningTable = table,
            TableAccount = account,
            IsActive = true,
            CreatedAt = now
        };
        foreach (var cents in new[] { 200, 300 })
        {
            var order = new Order
            {
                CustomerName = "Waiter contract",
                DiningTable = table,
                TableAccount = account,
                Session = session,
                Status = OrderStatus.PendingWaitress,
                SubtotalCents = cents,
                TotalCents = cents,
                CreatedAt = now
            };
            order.Items.Add(new OrderItem
            {
                ProductNameSnapshot = "Past product",
                UnitPriceCents = cents,
                Quantity = 1,
                LineTotalCents = cents
            });
            account.Orders.Add(order);
        }
        try
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var database = GetDatabase(scope.ServiceProvider, provider);
                user.PasswordHash = scope.ServiceProvider.GetRequiredService<PasswordHashingService>()
                    .Hash(user, "waiter-provider-password");
                database.Set<User>().Add(user);
                database.Set<TableAccount>().Add(account);
                await database.SaveChangesAsync();
            }

            using var login = await client.PostAsJsonAsync("/api/auth/login", new
            {
                email = user.Email,
                password = "waiter-provider-password"
            });
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            using var loginBody = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
            var accessToken = loginBody.RootElement.GetProperty("accessToken").GetString();

            using var batchRequest = new HttpRequestMessage(HttpMethod.Post,
                $"/api/tables/{table.Id}/orders/send-to-kitchen");
            batchRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var batched = await client.SendAsync(batchRequest);
            Assert.Equal(HttpStatusCode.OK, batched.StatusCode);
            using var batchBody = JsonDocument.Parse(await batched.Content.ReadAsStringAsync());
            Assert.Equal(2, batchBody.RootElement.GetProperty("affectedCount").GetInt32());

            using var closeRequest = new HttpRequestMessage(HttpMethod.Post,
                $"/api/tables/{table.Id}/account/close");
            closeRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var closed = await client.SendAsync(closeRequest);
            Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
            using var accountBody = JsonDocument.Parse(await closed.Content.ReadAsStringAsync());
            Assert.Equal("CLOSED", accountBody.RootElement.GetProperty("status").GetString());
            Assert.Equal(500, accountBody.RootElement.GetProperty("totalCents").GetInt64());

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var database = GetDatabase(scope.ServiceProvider, provider);
                Assert.Equal(2, await database.Set<Order>().CountAsync(value => value.TableAccountId == account.Id
                    && value.Status == OrderStatus.SentToKitchen && value.ApprovedByUserId == user.Id));
                Assert.False((await database.Set<TableOrderSession>().SingleAsync(value => value.Id == session.Id)).IsActive);
                Assert.Equal(500, (await database.Set<TableAccount>().SingleAsync(value => value.Id == account.Id)).FinalTotalCents);
            }
        }
        finally
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var database = GetDatabase(scope.ServiceProvider, provider);
            var orderIds = await database.Set<Order>().Where(value => value.TableAccountId == account.Id)
                .Select(value => value.Id).ToArrayAsync();
            await database.Set<OrderItem>().Where(value => orderIds.Contains(value.OrderId)).ExecuteDeleteAsync();
            await database.Set<Order>().Where(value => value.TableAccountId == account.Id).ExecuteDeleteAsync();
            await database.Set<TableOrderSession>().Where(value => value.Id == session.Id).ExecuteDeleteAsync();
            await database.Set<TableAccount>().Where(value => value.Id == account.Id).ExecuteDeleteAsync();
            await database.Set<DiningTable>().Where(value => value.Id == table.Id).ExecuteDeleteAsync();
            var familyIds = await database.Set<RefreshTokenFamily>().Where(value => value.UserId == user.Id)
                .Select(value => value.Id).ToArrayAsync();
            await database.Set<RefreshToken>().Where(value => familyIds.Contains(value.FamilyId)).ExecuteDeleteAsync();
            await database.Set<RefreshTokenFamily>().Where(value => value.UserId == user.Id).ExecuteDeleteAsync();
            await database.Set<User>().Where(value => value.Id == user.Id).ExecuteDeleteAsync();
        }
    }

    [Theory]
    [InlineData(PersistenceProvider.SqlServer)]
    [InlineData(PersistenceProvider.PostgreSql)]
    public async Task Menu_management_and_public_visibility_contract_is_identical(PersistenceProvider provider)
    {
        Assert.NotNull(fixture);
        using var factory = new ProviderContractWebApplicationFactory(provider);
        using var client = factory.CreateClient();
        var owner = new User
        {
            Name = "Contract owner",
            Email = $"owner-{Guid.NewGuid():N}@example.com",
            Role = UserRole.Owner,
            CreatedAt = DateTimeOffset.UtcNow
        };
        var waiter = new User
        {
            Name = "Contract waiter",
            Email = $"waiter-{Guid.NewGuid():N}@example.com",
            Role = UserRole.Waiter,
            CreatedAt = DateTimeOffset.UtcNow
        };
        Guid? categoryId = null;
        Guid? productId = null;
        try
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var database = GetDatabase(scope.ServiceProvider, provider);
                var passwords = scope.ServiceProvider.GetRequiredService<PasswordHashingService>();
                owner.PasswordHash = passwords.Hash(owner, "owner-test-password");
                waiter.PasswordHash = passwords.Hash(waiter, "waiter-test-password");
                database.Set<User>().AddRange(owner, waiter);
                await database.SaveChangesAsync();
            }

            async Task<string> LoginAsync(User user, string password)
            {
                using var response = await client.PostAsJsonAsync("/api/auth/login", new { user.Email, password });
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                return body.RootElement.GetProperty("accessToken").GetString()!;
            }
            var ownerToken = await LoginAsync(owner, "owner-test-password");
            var waiterToken = await LoginAsync(waiter, "waiter-test-password");

            using (var denied = new HttpRequestMessage(HttpMethod.Post, "/api/categories")
            { Content = JsonContent.Create(new { name = "Denied category" }) })
            {
                denied.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", waiterToken);
                using var response = await client.SendAsync(denied);
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            }

            using (var create = new HttpRequestMessage(HttpMethod.Post, "/api/categories")
            { Content = JsonContent.Create(new { name = $"Provider {Guid.NewGuid():N}" }) })
            {
                create.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ownerToken);
                using var response = await client.SendAsync(create);
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                categoryId = body.RootElement.GetProperty("id").GetGuid();
            }

            using (var create = new HttpRequestMessage(HttpMethod.Post, "/api/products")
            {
                Content = JsonContent.Create(new
                {
                    name = "Hidden product",
                    price = 12.34m,
                    available = false,
                    categoryId
                })
            })
            {
                create.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ownerToken);
                using var response = await client.SendAsync(create);
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                productId = body.RootElement.GetProperty("id").GetGuid();
                Assert.Equal(12.34m, body.RootElement.GetProperty("price").GetDecimal());
            }

            using (var hidden = await client.GetAsync($"/api/products/{productId}"))
                Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
            using (var visible = new HttpRequestMessage(HttpMethod.Get, $"/api/products/{productId}"))
            {
                visible.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ownerToken);
                using var response = await client.SendAsync(visible);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }

            using (var remove = new HttpRequestMessage(HttpMethod.Delete, $"/api/categories/{categoryId}"))
            {
                remove.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ownerToken);
                using var response = await client.SendAsync(remove);
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            }
        }
        finally
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var database = GetDatabase(scope.ServiceProvider, provider);
            if (productId is Guid id)
                await database.Set<Product>().Where(value => value.Id == id).ExecuteDeleteAsync();
            if (categoryId is Guid category)
                await database.Set<Category>().Where(value => value.Id == category).ExecuteDeleteAsync();
            var ids = new[] { owner.Id, waiter.Id };
            var families = await database.Set<RefreshTokenFamily>().Where(value => ids.Contains(value.UserId))
                .Select(value => value.Id).ToArrayAsync();
            await database.Set<RefreshToken>().Where(value => families.Contains(value.FamilyId)).ExecuteDeleteAsync();
            await database.Set<RefreshTokenFamily>().Where(value => ids.Contains(value.UserId)).ExecuteDeleteAsync();
            await database.Set<User>().Where(value => ids.Contains(value.Id)).ExecuteDeleteAsync();
        }
    }

    private static string ReadCookie(HttpResponseMessage response) =>
        response.Headers.GetValues("Set-Cookie").Single().Split(';', 2)[0];

    private static async Task<HttpResponseMessage> SendRefreshAsync(HttpClient client, string cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        request.Headers.Add("Origin", "http://localhost:5173");
        request.Headers.Add("Cookie", cookie);
        return await client.SendAsync(request);
    }

    private static DbContext GetDatabase(IServiceProvider services, PersistenceProvider provider) =>
        provider == PersistenceProvider.PostgreSql
            ? services.GetRequiredService<PostgreSqlDbContext>()
            : services.GetRequiredService<CardapioDbContext>();
}

public sealed class ProviderContractWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly Dictionary<string, string?> _originalEnvironment = new(StringComparer.Ordinal);

    public ProviderContractWebApplicationFactory(PersistenceProvider provider)
    {
        var connectionString = provider == PersistenceProvider.PostgreSql
            ? "Host=127.0.0.1;Port=5433;Database=CardapioPostgreSqlTests;Username=postgres"
            : LoadSqlServerTestConnectionString();
        SetEnvironment("ASPNETCORE_ENVIRONMENT", "Development");
        SetEnvironment("Persistence__Provider", provider.ToString());
        SetEnvironment("ConnectionStrings__Default", connectionString);
        SetEnvironment("JWT_SECRET", "unit-test-secret-that-is-at-least-32-bytes-long");
        SetEnvironment("CORS_ORIGINS", "http://localhost:5173");
        SetEnvironment("DevelopmentOwner__Email", null);
        SetEnvironment("DevelopmentOwner__Password", null);
        SetEnvironment("NODE_ENV", null);
        SetEnvironment("PORT", null);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        foreach (var (name, value) in _originalEnvironment)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    private void SetEnvironment(string name, string? value)
    {
        if (!_originalEnvironment.ContainsKey(name))
        {
            _originalEnvironment[name] = Environment.GetEnvironmentVariable(name);
        }
        Environment.SetEnvironmentVariable(name, value);
    }

    private static string LoadSqlServerTestConnectionString()
    {
        var configuration = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.Development.json", optional: false).Build();
        var connectionString = configuration.GetConnectionString("Test")
            ?? throw new InvalidOperationException("The dedicated SQL Server test connection is missing.");
        if (new SqlConnectionStringBuilder(connectionString).InitialCatalog != "CardapioTests")
        {
            throw new InvalidOperationException("The SQL Server test connection must use CardapioTests.");
        }
        return connectionString;
    }
}
