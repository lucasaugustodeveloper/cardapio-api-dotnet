using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cardapio.Domain;
using Cardapio.Infrastructure.Persistence;
using Cardapio.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Cardapio.IntegrationTests;

[Collection("API boundary")]
public sealed class TableOrdersContractTests(ApiTestWebApplicationFactory factory) : IClassFixture<ApiTestWebApplicationFactory>
{
    [Fact]
    public async Task Participant_order_freezes_own_basket_and_batch_routes_apply_account_scope()
    {
        var manager = await CreateUserAsync(UserRole.Manager);
        var waiter = await CreateUserAsync(UserRole.Waiter);
        var kitchen = await CreateUserAsync(UserRole.Kitchen);
        using var admin = await AuthenticatedClientAsync(manager);
        using var authorized = await AuthenticatedClientAsync(waiter);
        using var denied = await AuthenticatedClientAsync(kitchen);
        using var client = factory.CreateClient();
        var table = await CreateTableAsync(admin);
        var categoryId = await CreateCategoryAsync(admin);
        var productId = await CreateProductAsync(admin, categoryId);
        var anotherProductId = await CreateProductAsync(admin, categoryId);
        string? failureTrigger = null;
        try
        {
            var first = await JoinAsync(client, table.Token, "Ana");
            var second = await JoinAsync(client, table.Token, "Bia");
            await AddItemAsync(client, first, second.Revision, productId, 2, "sem cebola");
            await AddItemAsync(client, second, second.Revision + 1, anotherProductId, 1, null);

            using var sent = await SendOrderAsync(client, first.SessionId, first.Token, "/orders");
            using var sentBody = JsonDocument.Parse(await sent.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
            var orderId = sentBody.RootElement.GetProperty("id").GetGuid();
            var trackingToken = sentBody.RootElement.GetProperty("trackingToken").GetString()!;
            Assert.Equal("PENDING_WAITRESS", sentBody.RootElement.GetProperty("status").GetString());
            Assert.Equal("Ana", sentBody.RootElement.GetProperty("customerName").GetString());
            Assert.Equal(250, sentBody.RootElement.GetProperty("subtotalCents").GetInt32());
            Assert.Equal(250, sentBody.RootElement.GetProperty("totalCents").GetInt32());
            var responseItem = Assert.Single(sentBody.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal(first.ParticipantId, responseItem.GetProperty("participantId").GetGuid());
            Assert.Equal("Ana", responseItem.GetProperty("participantName").GetString());
            Assert.Equal("Produto de teste", responseItem.GetProperty("productName").GetString());
            Assert.Equal(125, responseItem.GetProperty("unitPriceCents").GetInt32());
            Assert.Equal(1.25m, responseItem.GetProperty("unitPrice").GetDecimal());
            Assert.Equal(2, responseItem.GetProperty("quantity").GetInt32());
            Assert.Equal("sem cebola", responseItem.GetProperty("observation").GetString());
            Assert.Equal(250, responseItem.GetProperty("lineTotalCents").GetInt32());
            Assert.DoesNotContain("trackingTokenHash", sentBody.RootElement.GetRawText());
            Assert.Equal(Sha256(trackingToken), await ReadTrackingHashAsync(orderId));
            await ChangeProductSnapshotAsync(productId, "Nome alterado", 9999);
            Assert.Equal(("Produto de teste", 125, 2, "sem cebola", "Ana"), await ReadOrderSnapshotAsync(orderId));

            Assert.Equal(0, await BasketCountAsync(first.ParticipantId));
            Assert.Equal(1, await BasketCountAsync(second.ParticipantId));
            using var session = await GetSessionAsync(client, first.SessionId, first.Token);
            using var sessionBody = JsonDocument.Parse(await session.Content.ReadAsStringAsync());
            Assert.Single(sessionBody.RootElement.GetProperty("orders").EnumerateArray());
            Assert.False(sessionBody.RootElement.GetProperty("orders")[0].TryGetProperty("trackingToken", out _));

            using var trackingRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/orders/{orderId}/tracking");
            trackingRequest.Headers.Add("X-Order-Tracking-Token", trackingToken);
            using var tracking = await client.SendAsync(trackingRequest);
            using var trackingBody = JsonDocument.Parse(await tracking.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, tracking.StatusCode);
            Assert.DoesNotContain("trackingToken", trackingBody.RootElement.GetRawText());

            using var listed = await authorized.GetAsync($"/api/tables/{table.Id}/orders");
            using var listedBody = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
            Assert.Contains(listedBody.RootElement.GetProperty("orders").EnumerateArray(), order => order.GetProperty("id").GetGuid() == orderId);
            Assert.Equal(250, listedBody.RootElement.GetProperty("totalCents").GetInt64());
            using var forbiddenList = await denied.GetAsync($"/api/tables/{table.Id}/orders");
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenList.StatusCode);

            using var secondOrderResponse = await SendOrderAsync(client, second.SessionId, second.Token, "/orders");
            using var secondOrderBody = JsonDocument.Parse(await secondOrderResponse.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.Created, secondOrderResponse.StatusCode);
            var secondOrderId = secondOrderBody.RootElement.GetProperty("id").GetGuid();

            using var deniedBatch = await denied.PostAsync($"/api/tables/{table.Id}/orders/send-to-kitchen", null);
            Assert.Equal(HttpStatusCode.Forbidden, deniedBatch.StatusCode);
            var approvals = await Task.WhenAll(
                authorized.PostAsync($"/api/tables/{table.Id}/orders/send-to-kitchen", null),
                authorized.PostAsync($"/api/tables/{table.Id}/orders/send-to-kitchen", null));
            using var approvedFirst = approvals[0];
            using var approvedSecond = approvals[1];
            Assert.Equal(HttpStatusCode.OK, approvedFirst.StatusCode);
            Assert.Equal(HttpStatusCode.OK, approvedSecond.StatusCode);
            using var approvalBody1 = JsonDocument.Parse(await approvedFirst.Content.ReadAsStringAsync());
            using var approvalBody2 = JsonDocument.Parse(await approvedSecond.Content.ReadAsStringAsync());
            Assert.Equal(2, approvalBody1.RootElement.GetProperty("affectedCount").GetInt32()
                + approvalBody2.RootElement.GetProperty("affectedCount").GetInt32());
            Assert.Equal((UserRole.Waiter, true), await ReadApprovalAsync(orderId, waiter.Id));
            Assert.Equal((UserRole.Waiter, true), await ReadApprovalAsync(secondOrderId, waiter.Id));

            using var cancelledByOwner = await CancelOrderAsync(client, orderId, second.Token);
            Assert.Equal(HttpStatusCode.Unauthorized, cancelledByOwner.StatusCode);
            var sortedOrderIds = await ReadOrderIdsAsync(table.Id);
            failureTrigger = await CreateFailureTriggerAsync(sortedOrderIds[^1]);
            using var failedBatch = await authorized.PostAsync($"/api/tables/{table.Id}/orders/cancel", null);
            Assert.Equal(HttpStatusCode.InternalServerError, failedBatch.StatusCode);
            Assert.Equal(OrderStatus.SentToKitchen, await ReadOrderStatusAsync(sortedOrderIds[0]));
            Assert.Equal(OrderStatus.SentToKitchen, await ReadOrderStatusAsync(sortedOrderIds[^1]));
            await DropFailureTriggerAsync(failureTrigger);
            failureTrigger = null;
            using var cancelBatch = await authorized.PostAsync($"/api/tables/{table.Id}/orders/cancel", null);
            Assert.Equal(HttpStatusCode.OK, cancelBatch.StatusCode);
            using var cancelBatchBody = JsonDocument.Parse(await cancelBatch.Content.ReadAsStringAsync());
            Assert.Equal(2, cancelBatchBody.RootElement.GetProperty("affectedCount").GetInt32());
            Assert.Equal(OrderStatus.Cancelled, await ReadOrderStatusAsync(orderId));
            Assert.Equal(OrderStatus.Cancelled, await ReadOrderStatusAsync(secondOrderId));
            using var emptyCancelBatch = await authorized.PostAsync($"/api/tables/{table.Id}/orders/cancel", null);
            using var emptyCancelBody = JsonDocument.Parse(await emptyCancelBatch.Content.ReadAsStringAsync());
            Assert.Equal(0, emptyCancelBody.RootElement.GetProperty("affectedCount").GetInt32());
            using var afterCancellation = await authorized.GetAsync($"/api/tables/{table.Id}/orders");
            using var afterCancellationBody = JsonDocument.Parse(await afterCancellation.Content.ReadAsStringAsync());
            Assert.Empty(afterCancellationBody.RootElement.GetProperty("orders").EnumerateArray());
            Assert.Equal(0, afterCancellationBody.RootElement.GetProperty("totalCents").GetInt64());
        }
        finally
        {
            if (failureTrigger is not null) await DropFailureTriggerAsync(failureTrigger);
            await DeleteFeatureDataAsync(table.Id, categoryId, productId, anotherProductId);
            await DeleteUserAsync(manager.Id);
            await DeleteUserAsync(waiter.Id);
            await DeleteUserAsync(kitchen.Id);
        }
    }

    [Fact]
    public async Task Confirm_alias_returns_confirmed_and_empty_basket_cannot_create_an_order()
    {
        var manager = await CreateUserAsync(UserRole.Manager);
        using var admin = await AuthenticatedClientAsync(manager);
        using var client = factory.CreateClient();
        var table = await CreateTableAsync(admin);
        var categoryId = await CreateCategoryAsync(admin);
        var productId = await CreateProductAsync(admin, categoryId);
        try
        {
            var participant = await JoinAsync(client, table.Token, "Caio");
            using var noToken = await SendOrderAsync(client, participant.SessionId, "", "/orders");
            using var empty = await SendOrderAsync(client, participant.SessionId, participant.Token, "/orders");
            Assert.Equal(HttpStatusCode.Unauthorized, noToken.StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, empty.StatusCode);
            using var emptyOrders = await admin.GetAsync($"/api/tables/{table.Id}/orders");
            using var emptyOrdersBody = JsonDocument.Parse(await emptyOrders.Content.ReadAsStringAsync());
            Assert.Empty(emptyOrdersBody.RootElement.GetProperty("orders").EnumerateArray());
            Assert.Equal(0, emptyOrdersBody.RootElement.GetProperty("totalCents").GetInt64());
            using var emptyApproval = await admin.PostAsync($"/api/tables/{table.Id}/orders/send-to-kitchen", null);
            using var emptyApprovalBody = JsonDocument.Parse(await emptyApproval.Content.ReadAsStringAsync());
            using var emptyCancellation = await admin.PostAsync($"/api/tables/{table.Id}/orders/cancel", null);
            using var emptyCancellationBody = JsonDocument.Parse(await emptyCancellation.Content.ReadAsStringAsync());
            Assert.Equal(0, emptyApprovalBody.RootElement.GetProperty("affectedCount").GetInt32());
            Assert.Equal(0, emptyCancellationBody.RootElement.GetProperty("affectedCount").GetInt32());

            await AddItemAsync(client, participant, participant.Revision, productId, 1, null);
            using var confirmed = await SendOrderAsync(client, participant.SessionId, participant.Token, "/confirm");
            using var body = JsonDocument.Parse(await confirmed.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.Created, confirmed.StatusCode);
            Assert.True(body.RootElement.GetProperty("confirmed").GetBoolean());
            Assert.Equal(0, await BasketCountAsync(participant.ParticipantId));
        }
        finally
        {
            await DeleteFeatureDataAsync(table.Id, categoryId, productId);
            await DeleteUserAsync(manager.Id);
        }
    }

    [Fact]
    public async Task Submit_order_rejects_unavailable_products_and_closed_account_without_clearing_basket()
    {
        var manager = await CreateUserAsync(UserRole.Manager);
        using var admin = await AuthenticatedClientAsync(manager);
        using var client = factory.CreateClient();
        var table = await CreateTableAsync(admin);
        var categoryId = await CreateCategoryAsync(admin);
        var productId = await CreateProductAsync(admin, categoryId);
        string? insertFailureTrigger = null;
        try
        {
            var participant = await JoinAsync(client, table.Token, "Dani");
            await AddItemAsync(client, participant, participant.Revision, productId, 1, null);
            await SetProductAvailabilityAsync(productId, false);
            using var unavailable = await SendOrderAsync(client, participant.SessionId, participant.Token, "/orders");
            Assert.Equal(HttpStatusCode.Conflict, unavailable.StatusCode);
            Assert.Equal(1, await BasketCountAsync(participant.ParticipantId));

            await SetProductAvailabilityAsync(productId, true);
            insertFailureTrigger = await CreateOrderInsertFailureTriggerAsync(participant.SessionId);
            using var failedInsert = await SendOrderAsync(client, participant.SessionId, participant.Token, "/orders");
            Assert.Equal(HttpStatusCode.InternalServerError, failedInsert.StatusCode);
            Assert.Equal(1, await BasketCountAsync(participant.ParticipantId));
            Assert.Equal(0, await OrderCountAsync(participant.SessionId));
            await DropFailureTriggerAsync(insertFailureTrigger);
            insertFailureTrigger = null;

            await SetAccountStatusAsync(participant.SessionId, TableAccountStatus.CloseRequested);
            using var closed = await SendOrderAsync(client, participant.SessionId, participant.Token, "/orders");
            Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode);
            Assert.Equal(1, await BasketCountAsync(participant.ParticipantId));
        }
        finally
        {
            if (insertFailureTrigger is not null) await DropFailureTriggerAsync(insertFailureTrigger);
            await DeleteFeatureDataAsync(table.Id, categoryId, productId);
            await DeleteUserAsync(manager.Id);
        }
    }

    private async Task<User> CreateUserAsync(UserRole role)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var user = new User
        {
            Name = "Test " + Guid.NewGuid().ToString("N"),
            Email = $"table-orders-{Guid.NewGuid():N}@example.com",
            Role = role,
            CreatedAt = DateTimeOffset.UtcNow
        };
        user.PasswordHash = scope.ServiceProvider.GetRequiredService<PasswordHashingService>().Hash(user, "tables-contract-password");
        database.Users.Add(user);
        await database.SaveChangesAsync();
        return user;
    }

    private async Task<HttpClient> AuthenticatedClientAsync(User user)
    {
        var client = factory.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { email = user.Email, password = "tables-contract-password" });
        using var body = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", body.RootElement.GetProperty("accessToken").GetString());
        return client;
    }

    private async Task<(Guid Id, string Token)> CreateTableAsync(HttpClient admin)
    {
        using var response = await admin.PostAsJsonAsync("/api/tables", new { label = "Mesa pedidos " + Guid.NewGuid().ToString("N") });
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var url = body.RootElement.GetProperty("menuUrl").GetString()!;
        return (body.RootElement.GetProperty("id").GetGuid(), url["/mesa/".Length..]);
    }

    private async Task<Guid> CreateCategoryAsync(HttpClient admin)
    {
        using var response = await admin.PostAsJsonAsync("/api/categories", new { name = "Categoria " + Guid.NewGuid().ToString("N") });
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return body.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CreateProductAsync(HttpClient admin, Guid categoryId)
    {
        using var response = await admin.PostAsJsonAsync("/api/products", new { name = "Produto de teste", price = 1.25m, categoryId, available = true });
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return body.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<(Guid SessionId, Guid ParticipantId, string Token, int Revision)> JoinAsync(HttpClient client, string tableToken, string name)
    {
        using var response = await client.PostAsJsonAsync("/api/table-order-sessions", new { tableToken, name });
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (body.RootElement.GetProperty("sessionId").GetGuid(), body.RootElement.GetProperty("participantId").GetGuid(),
            body.RootElement.GetProperty("participantToken").GetString()!, body.RootElement.GetProperty("revision").GetInt32());
    }

    private static async Task AddItemAsync(HttpClient client, (Guid SessionId, Guid ParticipantId, string Token, int Revision) participant,
        int revision, Guid productId, int quantity, string? observation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/table-order-sessions/{participant.SessionId}/items")
        {
            Content = JsonContent.Create(new { productId, quantity, observation })
        };
        request.Headers.Add("X-Table-Participant-Token", participant.Token);
        request.Headers.Add("If-Match", $"\"{revision}\"");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> SendOrderAsync(HttpClient client, Guid sessionId, string token, string suffix)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/table-order-sessions/{sessionId}{suffix}");
        if (token.Length > 0) request.Headers.Add("X-Table-Participant-Token", token);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> CancelOrderAsync(HttpClient client, Guid orderId, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{orderId}/participant-cancellation");
        request.Headers.Add("X-Table-Participant-Token", token);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> GetSessionAsync(HttpClient client, Guid sessionId, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/table-order-sessions/{sessionId}");
        request.Headers.Add("X-Table-Participant-Token", token);
        return await client.SendAsync(request);
    }

    private async Task ChangeProductSnapshotAsync(Guid productId, string name, int priceCents)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var product = await database.Products.SingleAsync(row => row.Id == productId);
        product.Name = name;
        product.PriceCents = priceCents;
        await database.SaveChangesAsync();
    }

    private async Task SetProductAvailabilityAsync(Guid productId, bool available)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var product = await database.Products.SingleAsync(row => row.Id == productId);
        product.Available = available;
        await database.SaveChangesAsync();
    }

    private async Task SetAccountStatusAsync(Guid sessionId, TableAccountStatus status)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var session = await database.TableOrderSessions.Include(row => row.TableAccount).SingleAsync(row => row.Id == sessionId);
        session.TableAccount.Status = status;
        await database.SaveChangesAsync();
    }

    private async Task<string> ReadTrackingHashAsync(Guid orderId)
    {
        using var scope = factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<CardapioDbContext>().Orders.SingleAsync(row => row.Id == orderId)).TrackingTokenHash!;
    }

    private async Task<(string Name, int Price, int Quantity, string? Observation, string Participant)> ReadOrderSnapshotAsync(Guid orderId)
    {
        using var scope = factory.Services.CreateScope();
        var item = await scope.ServiceProvider.GetRequiredService<CardapioDbContext>().OrderItems.SingleAsync(row => row.OrderId == orderId);
        return (item.ProductNameSnapshot, item.UnitPriceCents, item.Quantity, item.Observation, item.ParticipantNameSnapshot!);
    }

    private async Task<(UserRole? Role, bool Matches)> ReadApprovalAsync(Guid orderId, Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        var order = await scope.ServiceProvider.GetRequiredService<CardapioDbContext>().Orders.SingleAsync(row => row.Id == orderId);
        return (order.ApprovedByRole, order.ApprovedByUserId == userId && order.ApprovedAt is not null);
    }

    private async Task<OrderStatus> ReadOrderStatusAsync(Guid orderId)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CardapioDbContext>().Orders.Where(row => row.Id == orderId)
            .Select(row => row.Status).SingleAsync();
    }

    private async Task<Guid[]> ReadOrderIdsAsync(Guid tableId)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CardapioDbContext>().Orders.AsNoTracking()
            .Where(row => row.DiningTableId == tableId).OrderBy(row => row.Id).Select(row => row.Id).ToArrayAsync();
    }

    private async Task<string> CreateFailureTriggerAsync(Guid orderId)
    {
        const string name = "TR_TableOrders_Fail";
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
#pragma warning disable EF1002 // The interpolated value is a canonical GUID and the trigger identifier is fixed.
        await database.Database.ExecuteSqlRawAsync($"CREATE TRIGGER [TR_TableOrders_Fail] ON [Orders] AFTER UPDATE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted WHERE [Id] = '{orderId:D}' AND [Status] = N'CANCELLED') THROW 51000, 'Injected batch failure for atomicity test', 1; END");
#pragma warning restore EF1002
        return name;
    }

    private async Task<string> CreateOrderInsertFailureTriggerAsync(Guid sessionId)
    {
        const string name = "TR_TableOrders_Fail";
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
#pragma warning disable EF1002 // The interpolated value is a canonical GUID and the trigger identifier is fixed.
        await database.Database.ExecuteSqlRawAsync($"CREATE TRIGGER [TR_TableOrders_Fail] ON [Orders] AFTER INSERT AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted WHERE [SessionId] = '{sessionId:D}') THROW 51000, 'Injected order insert failure for atomicity test', 1; END");
#pragma warning restore EF1002
        return name;
    }

    private async Task DropFailureTriggerAsync(string name)
    {
        Assert.Equal("TR_TableOrders_Fail", name);
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<CardapioDbContext>().Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS [TR_TableOrders_Fail]");
    }

    private async Task<int> BasketCountAsync(Guid participantId)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CardapioDbContext>().TableOrderItems.CountAsync(row => row.ParticipantId == participantId);
    }

    private async Task<int> OrderCountAsync(Guid sessionId)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CardapioDbContext>().Orders.CountAsync(row => row.SessionId == sessionId);
    }

    private async Task DeleteFeatureDataAsync(Guid tableId, Guid categoryId, params Guid[] productIds)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var orders = await database.Orders.Where(row => row.DiningTableId == tableId).ToArrayAsync();
        database.OrderItems.RemoveRange(await database.OrderItems.Where(row => orders.Select(order => order.Id).Contains(row.OrderId)).ToArrayAsync());
        database.Orders.RemoveRange(orders);
        var table = await database.DiningTables.Include(row => row.Accounts).ThenInclude(row => row.Sessions)
            .SingleOrDefaultAsync(row => row.Id == tableId);
        if (table is not null)
        {
            foreach (var account in table.Accounts)
            {
                foreach (var session in account.Sessions)
                {
                    var participants = await database.TableOrderParticipants.Where(row => row.SessionId == session.Id).ToArrayAsync();
                    database.TableOrderItems.RemoveRange(await database.TableOrderItems.Where(row => participants.Select(participant => participant.Id).Contains(row.ParticipantId)).ToArrayAsync());
                    database.TableOrderParticipants.RemoveRange(participants);
                }
                database.TableOrderSessions.RemoveRange(account.Sessions);
            }
            database.TableAccounts.RemoveRange(table.Accounts);
            database.DiningTables.Remove(table);
        }
        database.Products.RemoveRange(await database.Products.Where(row => productIds.Contains(row.Id)).ToArrayAsync());
        var category = await database.Categories.SingleOrDefaultAsync(row => row.Id == categoryId);
        if (category is not null) database.Categories.Remove(category);
        await database.SaveChangesAsync();
    }

    private async Task DeleteUserAsync(Guid id)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var user = await database.Users.Include(row => row.RefreshTokenFamilies).ThenInclude(row => row.Tokens).SingleOrDefaultAsync(row => row.Id == id);
        if (user is null) return;
        var tokens = user.RefreshTokenFamilies.SelectMany(row => row.Tokens).ToArray();
        foreach (var token in tokens) token.ReplacedByToken = null;
        database.RefreshTokens.RemoveRange(tokens);
        database.RefreshTokenFamilies.RemoveRange(user.RefreshTokenFamilies);
        database.Users.Remove(user);
        await database.SaveChangesAsync();
    }

    private static string Sha256(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
