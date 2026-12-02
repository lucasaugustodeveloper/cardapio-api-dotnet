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
public sealed class TablesContractTests(ApiTestWebApplicationFactory factory) : IClassFixture<ApiTestWebApplicationFactory>
{
    [Fact]
    public async Task Table_management_enforces_role_label_filters_and_qr_rotation_contract()
    {
        var manager = await CreateUserAsync(UserRole.Manager);
        var waiter = await CreateUserAsync(UserRole.Waiter);
        using var admin = await AuthenticatedClientAsync(manager);
        using var denied = await AuthenticatedClientAsync(waiter);
        using var publicClient = factory.CreateClient();
        var tableIds = new List<Guid>();
        var tokens = new List<string>();
        try
        {
            using var unauthenticated = await publicClient.GetAsync("/api/tables");
            using var forbidden = await denied.GetAsync("/api/tables");
            using var invalidEmpty = await admin.PostAsJsonAsync("/api/tables", new { label = " " });
            using var invalidLong = await admin.PostAsJsonAsync("/api/tables", new { label = new string('x', 81) });
            Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, invalidEmpty.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, invalidLong.StatusCode);

            var created = await CreateTableAsync(admin, new string('M', 80));
            tableIds.Add(created.Id);
            tokens.Add(created.Token);
            await SeedClosedAccountAsync(created.Id, new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));
            var oneCharacter = await CreateTableAsync(admin, "A");
            tableIds.Add(oneCharacter.Id);
            tokens.Add(oneCharacter.Token);
            using (var deleteOneCharacter = await admin.DeleteAsync($"/api/tables/{oneCharacter.Id}"))
                Assert.Equal(HttpStatusCode.NoContent, deleteOneCharacter.StatusCode);
            using var deletedToken = await publicClient.GetAsync("/api/tables/resolve/" + oneCharacter.Token);
            using var deletedJoin = await publicClient.PostAsJsonAsync("/api/table-order-sessions", new { tableToken = oneCharacter.Token, name = "Ana" });
            Assert.Equal(HttpStatusCode.NotFound, deletedToken.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, deletedJoin.StatusCode);
            Assert.StartsWith("/mesa/", created.MenuUrl);
            Assert.Equal("/mesa/" + created.Token, created.MenuUrl);
            Assert.Equal(Sha256(created.Token), await ReadQrHashAsync(created.Id));

            using var resolved = await publicClient.GetAsync("/api/tables/resolve/" + created.Token);
            using var resolvedBody = JsonDocument.Parse(await resolved.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
            Assert.Equal(new string('M', 80), resolvedBody.RootElement.GetProperty("label").GetString());

            using var rotated = await admin.PatchAsync($"/api/tables/{created.Id}/qr-token", null);
            using var rotatedBody = JsonDocument.Parse(await rotated.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, rotated.StatusCode);
            var rotatedUrl = rotatedBody.RootElement.GetProperty("menuUrl").GetString()!;
            var rotatedToken = rotatedUrl["/mesa/".Length..];
            tokens.Add(rotatedToken);
            Assert.Equal(Sha256(rotatedToken), await ReadQrHashAsync(created.Id));
            using var oldToken = await publicClient.GetAsync("/api/tables/resolve/" + created.Token);
            using var newToken = await publicClient.GetAsync("/api/tables/resolve/" + rotatedToken);
            Assert.Equal(HttpStatusCode.NotFound, oldToken.StatusCode);
            Assert.Equal(HttpStatusCode.OK, newToken.StatusCode);

            using var tables = await admin.GetAsync("/api/tables?active=true");
            using var tablesBody = JsonDocument.Parse(await tables.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, tables.StatusCode);
            Assert.Contains(tablesBody.RootElement.EnumerateArray(), row => row.GetProperty("id").GetGuid() == created.Id);
            foreach (var query in new[] { "?active=maybe", "?from=2026-03-01", "?to=not-a-date", "?from=2026-03-02T00:00:00Z&to=2026-03-01T00:00:00Z" })
            {
                using var invalidFilter = await admin.GetAsync("/api/tables" + query);
                Assert.Equal(HttpStatusCode.BadRequest, invalidFilter.StatusCode);
            }

            using var deactivated = await admin.PatchAsync($"/api/tables/{created.Id}/deactivate", null);
            using var blocked = await publicClient.GetAsync("/api/tables/resolve/" + rotatedToken);
            Assert.Equal(HttpStatusCode.NoContent, deactivated.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, blocked.StatusCode);
            using var blockedJoin = await publicClient.PostAsJsonAsync("/api/table-order-sessions", new { tableToken = rotatedToken, name = "Ana" });
            Assert.Equal(HttpStatusCode.NotFound, blockedJoin.StatusCode);
            using var inactiveList = await admin.GetAsync("/api/tables?active=false");
            using var inactiveListBody = JsonDocument.Parse(await inactiveList.Content.ReadAsStringAsync());
            Assert.Contains(inactiveListBody.RootElement.EnumerateArray(), row => row.GetProperty("id").GetGuid() == created.Id);
            using var inclusiveDateRange = await admin.GetAsync("/api/tables?from=2026-03-01T12:00:00Z&to=2026-03-02T00:00:00Z");
            using var inclusiveDateBody = JsonDocument.Parse(await inclusiveDateRange.Content.ReadAsStringAsync());
            Assert.Contains(inclusiveDateBody.RootElement.EnumerateArray(), row => row.GetProperty("id").GetGuid() == created.Id);
            using var exclusiveUpperBound = await admin.GetAsync("/api/tables?from=2026-03-01T00:00:00Z&to=2026-03-01T12:00:00Z");
            using var exclusiveDateBody = JsonDocument.Parse(await exclusiveUpperBound.Content.ReadAsStringAsync());
            Assert.DoesNotContain(exclusiveDateBody.RootElement.EnumerateArray(), row => row.GetProperty("id").GetGuid() == created.Id);
            using var deleted = await admin.DeleteAsync($"/api/tables/{created.Id}");
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            using var listAfterDelete = await admin.GetAsync("/api/tables");
            using var deletedList = JsonDocument.Parse(await listAfterDelete.Content.ReadAsStringAsync());
            Assert.DoesNotContain(deletedList.RootElement.EnumerateArray(), row => row.GetProperty("id").GetGuid() == created.Id);
            using var missing = await admin.PatchAsync($"/api/tables/{Guid.NewGuid()}/deactivate", null);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
        finally
        {
            await DeleteTablesAsync(tableIds);
            await DeleteUserAsync(manager.Id);
            await DeleteUserAsync(waiter.Id);
        }
    }

    [Fact]
    public async Task Qr_entry_joins_one_session_and_participant_tokens_are_isolated_and_hashed()
    {
        var manager = await CreateUserAsync(UserRole.Manager);
        using var admin = await AuthenticatedClientAsync(manager);
        using var publicClient = factory.CreateClient();
        var created = await CreateTableAsync(admin, "Mesa sessão");
        try
        {
            using var invalidToken = await publicClient.PostAsJsonAsync("/api/table-order-sessions", new { tableToken = "invalid", name = "Ana" });
            using var emptyName = await publicClient.PostAsJsonAsync("/api/table-order-sessions", new { tableToken = created.Token, name = " " });
            using var tooLongName = await publicClient.PostAsJsonAsync("/api/table-order-sessions", new { tableToken = created.Token, name = new string('a', 121) });
            Assert.Equal(HttpStatusCode.NotFound, invalidToken.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, emptyName.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, tooLongName.StatusCode);

            var joins = await Task.WhenAll(
                JoinAsync(publicClient, created.Token, new string('A', 120)),
                JoinAsync(publicClient, created.Token, "Ana"));
            var orderedJoins = joins.OrderBy(join => join.InitialRevision).ToArray();
            var first = orderedJoins[0];
            var second = orderedJoins[1];
            Assert.Equal(first.SessionId, second.SessionId);
            Assert.NotEqual(first.ParticipantId, second.ParticipantId);
            Assert.NotEqual(first.ParticipantToken, second.ParticipantToken);
            Assert.Equal(first.InitialRevision + 1, second.InitialRevision);
            Assert.Equal(Sha256(first.ParticipantToken), await ReadParticipantHashAsync(first.ParticipantId));
            Assert.DoesNotContain(first.ParticipantToken, await ReadParticipantHashAsync(first.ParticipantId));

            using var sessionRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/table-order-sessions/{first.SessionId}");
            sessionRequest.Headers.Add("X-Table-Participant-Token", first.ParticipantToken);
            using var session = await publicClient.SendAsync(sessionRequest);
            using var sessionBody = JsonDocument.Parse(await session.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, session.StatusCode);
            Assert.Equal(2, sessionBody.RootElement.GetProperty("participants").GetArrayLength());
            Assert.Equal(second.InitialRevision, sessionBody.RootElement.GetProperty("revision").GetInt32());
            Assert.Empty(sessionBody.RootElement.GetProperty("orders").EnumerateArray());
            Assert.Equal(0, sessionBody.RootElement.GetProperty("basketTotalCents").GetInt64());

            using var missingToken = await publicClient.GetAsync($"/api/table-order-sessions/{first.SessionId}");
            Assert.Equal(HttpStatusCode.Unauthorized, missingToken.StatusCode);
        }
        finally
        {
            await DeleteTablesAsync([created.Id]);
            await DeleteUserAsync(manager.Id);
        }
    }

    [Fact]
    public async Task Session_basket_validates_edges_ownership_and_revision_before_mutating()
    {
        var manager = await CreateUserAsync(UserRole.Manager);
        using var admin = await AuthenticatedClientAsync(manager);
        using var publicClient = factory.CreateClient();
        Guid categoryId = Guid.Empty;
        Guid productId = Guid.Empty;
        Guid unavailableId = Guid.Empty;
        Guid deletedId = Guid.Empty;
        var table = await CreateTableAsync(admin, "Mesa cesta");
        try
        {
            categoryId = await CreateCategoryAsync(admin);
            productId = await CreateProductAsync(admin, categoryId, available: true);
            unavailableId = await CreateProductAsync(admin, categoryId, available: false);
            deletedId = await CreateProductAsync(admin, categoryId, available: true);
            using (var deleteProduct = await admin.DeleteAsync($"/api/products/{deletedId}")) Assert.Equal(HttpStatusCode.NoContent, deleteProduct.StatusCode);
            var first = await JoinAsync(publicClient, table.Token, "Bia");
            var second = await JoinAsync(publicClient, table.Token, "Caio");
            first = (first.SessionId, first.ParticipantId, first.ParticipantToken, second.InitialRevision);

            using var invalidObservation = await AddItemAsync(publicClient, first, first.InitialRevision, productId, 1, new string('o', 501));
            Assert.Equal(HttpStatusCode.BadRequest, invalidObservation.StatusCode);
            using var unavailable = await AddItemAsync(publicClient, first, first.InitialRevision, unavailableId, 1, null);
            Assert.Equal(HttpStatusCode.Conflict, unavailable.StatusCode);
            using var deleted = await AddItemAsync(publicClient, first, first.InitialRevision, deletedId, 1, null);
            Assert.Equal(HttpStatusCode.Conflict, deleted.StatusCode);
            using var zeroQuantity = await AddItemAsync(publicClient, first, first.InitialRevision, productId, 0, null);
            using var tooMany = await AddItemAsync(publicClient, first, first.InitialRevision, productId, 100, null);
            Assert.Equal(HttpStatusCode.BadRequest, zeroQuantity.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
            using var missingRevision = await AddWithoutRevisionAsync(publicClient, first, productId);
            Assert.Equal(HttpStatusCode.BadRequest, missingRevision.StatusCode);

            using var added = await AddItemAsync(publicClient, first, first.InitialRevision, productId, 1, new string('o', 500));
            using var addedBody = JsonDocument.Parse(await added.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, added.StatusCode);
            var revision = addedBody.RootElement.GetProperty("session").GetProperty("revision").GetInt32();
            var itemId = addedBody.RootElement.GetProperty("itemId").GetGuid();
            Assert.Equal(first.InitialRevision + 1, revision);
            Assert.Single(addedBody.RootElement.GetProperty("session").GetProperty("participants").EnumerateArray()
                .Single(row => row.GetProperty("id").GetGuid() == first.ParticipantId).GetProperty("basket").EnumerateArray());
            using var stale = await AddItemAsync(publicClient, first, first.InitialRevision, productId, 99, null);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

            using var updateSameProduct = await AddItemAsync(publicClient, first, revision, productId, 99, null);
            using var updateBody = JsonDocument.Parse(await updateSameProduct.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, updateSameProduct.StatusCode);
            Assert.Equal(itemId, updateBody.RootElement.GetProperty("itemId").GetGuid());
            revision++;

            using var crossParticipantDelete = await SendParticipantAsync(publicClient, HttpMethod.Delete,
                $"/api/table-order-sessions/{first.SessionId}/items/{itemId}", second.ParticipantToken, revision);
            Assert.Equal(HttpStatusCode.NotFound, crossParticipantDelete.StatusCode);

            using var ownDelete = await SendParticipantAsync(publicClient, HttpMethod.Delete,
                $"/api/table-order-sessions/{first.SessionId}/items/{itemId}", first.ParticipantToken, revision);
            Assert.Equal(HttpStatusCode.NoContent, ownDelete.StatusCode);
            revision++;
            using var readded = await AddItemAsync(publicClient, first, revision, productId, 1, null);
            Assert.Equal(HttpStatusCode.OK, readded.StatusCode);
            revision++;

            var concurrent = await Task.WhenAll(
                PutObservationAsync(publicClient, first, revision, "concorrente A"),
                PutObservationAsync(publicClient, first, revision, "concorrente B"));
            Assert.Equal(1, concurrent.Count(response => response.StatusCode == HttpStatusCode.OK));
            Assert.Equal(1, concurrent.Count(response => response.StatusCode == HttpStatusCode.Conflict));
            foreach (var response in concurrent) response.Dispose();
            revision++;
            using var tooLongParticipantObservation = await PutObservationAsync(publicClient, first, revision, new string('p', 501));
            Assert.Equal(HttpStatusCode.BadRequest, tooLongParticipantObservation.StatusCode);
            using var participantObservation = await PutObservationAsync(publicClient, first, revision, new string('p', 500));
            Assert.Equal(HttpStatusCode.OK, participantObservation.StatusCode);
            using var emptyObservation = await PutObservationAsync(publicClient, first, revision + 1, "");
            Assert.Equal(HttpStatusCode.OK, emptyObservation.StatusCode);
            Assert.Null(await ReadParticipantObservationAsync(first.ParticipantId));
            using var left = await SendParticipantAsync(publicClient, HttpMethod.Post,
                $"/api/table-order-sessions/{first.SessionId}/leave", first.ParticipantToken, revision + 2);
            Assert.Equal(HttpStatusCode.NoContent, left.StatusCode);
            Assert.Equal(0, await CountBasketItemsAsync(first.ParticipantId));
            using var inactiveParticipant = await GetSessionAsync(publicClient, first.SessionId, first.ParticipantToken);
            Assert.Equal(HttpStatusCode.NotFound, inactiveParticipant.StatusCode);
        }
        finally
        {
            await DeleteTablesAsync([table.Id]);
            if (categoryId != Guid.Empty) await DeleteMenuDataAsync(categoryId, productId, unavailableId, deletedId);
            await DeleteUserAsync(manager.Id);
        }
    }

    [Fact]
    public async Task Openapi_lists_phase_six_and_seven_routes_and_documents_participant_headers()
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/docs-json");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = document.RootElement.GetProperty("paths");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(paths.TryGetProperty("/api/tables", out var tables));
        Assert.True(tables.TryGetProperty("get", out _));
        Assert.True(tables.TryGetProperty("post", out _));
        Assert.True(paths.TryGetProperty("/api/tables/resolve/{token}", out _));
        Assert.True(paths.TryGetProperty("/api/tables/{id}/deactivate", out _));
        Assert.True(paths.TryGetProperty("/api/tables/{id}/qr-token", out _));
        Assert.True(paths.TryGetProperty("/api/tables/{id}", out var tableById));
        Assert.True(tableById.TryGetProperty("delete", out _));
        Assert.True(paths.TryGetProperty("/api/table-order-sessions", out _));
        Assert.True(paths.TryGetProperty("/api/table-order-sessions/{sessionId}", out var session));
        var sessionHeaders = session.GetProperty("get").GetProperty("parameters").EnumerateArray()
            .Select(parameter => parameter.GetProperty("name").GetString()).ToArray();
        Assert.Contains("X-Table-Participant-Token", sessionHeaders);
        Assert.True(paths.TryGetProperty("/api/table-order-sessions/{sessionId}/items", out var items));
        var itemHeaders = items.GetProperty("post").GetProperty("parameters").EnumerateArray()
            .Select(parameter => parameter.GetProperty("name").GetString()).ToArray();
        Assert.Contains("X-Table-Participant-Token", itemHeaders);
        Assert.Contains("If-Match", itemHeaders);
        Assert.True(paths.TryGetProperty("/api/table-order-sessions/{sessionId}/participants/me/observation", out var observation));
        Assert.True(observation.TryGetProperty("put", out _));
        Assert.True(paths.TryGetProperty("/api/table-order-sessions/{sessionId}/items/{itemId}", out var itemById));
        Assert.True(itemById.TryGetProperty("delete", out _));
        Assert.True(paths.TryGetProperty("/api/table-order-sessions/{sessionId}/leave", out var leave));
        Assert.True(leave.TryGetProperty("post", out _));
        Assert.True(paths.TryGetProperty("/api/table-order-sessions/{sessionId}/orders", out var submitOrder));
        var submitHeaders = submitOrder.GetProperty("post").GetProperty("parameters").EnumerateArray()
            .Select(parameter => parameter.GetProperty("name").GetString()).ToArray();
        Assert.Contains("X-Table-Participant-Token", submitHeaders);
        Assert.True(paths.TryGetProperty("/api/table-order-sessions/{sessionId}/confirm", out _));
        Assert.True(paths.TryGetProperty("/api/tables/{tableId}/orders", out var tableOrders));
        Assert.True(tableOrders.TryGetProperty("get", out _));
        Assert.True(paths.TryGetProperty("/api/tables/{tableId}/orders/send-to-kitchen", out var sendBatch));
        Assert.True(sendBatch.TryGetProperty("post", out _));
        Assert.True(paths.TryGetProperty("/api/tables/{tableId}/orders/cancel", out var cancelBatch));
        Assert.True(cancelBatch.TryGetProperty("post", out _));
    }

    [Fact]
    public async Task Cors_preflight_allows_the_participant_and_revision_headers()
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/table-order-sessions/00000000-0000-0000-0000-000000000000/items");
        request.Headers.Add("Origin", "http://localhost:5173");
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "x-table-participant-token,if-match,content-type");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var allowedHeaders = response.Headers.GetValues("Access-Control-Allow-Headers").Single();
        Assert.Contains("If-Match", allowedHeaders, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("X-Table-Participant-Token", allowedHeaders, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<User> CreateUserAsync(UserRole role)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var user = new User { Name = "Tables manager", Email = $"tables-{Guid.NewGuid():N}@example.com", Role = role, CreatedAt = DateTimeOffset.UtcNow };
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

    private async Task<(Guid Id, string Token, string MenuUrl)> CreateTableAsync(HttpClient admin, string label)
    {
        using var response = await admin.PostAsJsonAsync("/api/tables", new { label });
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var menuUrl = body.RootElement.GetProperty("menuUrl").GetString()!;
        Assert.Equal(label, body.RootElement.GetProperty("label").GetString());
        return (body.RootElement.GetProperty("id").GetGuid(), menuUrl["/mesa/".Length..], menuUrl);
    }

    private static async Task<(Guid SessionId, Guid ParticipantId, string ParticipantToken, int InitialRevision)> JoinAsync(HttpClient client, string tableToken, string name)
    {
        using var response = await client.PostAsJsonAsync("/api/table-order-sessions", new { tableToken, name });
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (body.RootElement.GetProperty("sessionId").GetGuid(), body.RootElement.GetProperty("participantId").GetGuid(),
            body.RootElement.GetProperty("participantToken").GetString()!, body.RootElement.GetProperty("revision").GetInt32());
    }

    private static async Task<HttpResponseMessage> AddItemAsync(HttpClient client, (Guid SessionId, Guid ParticipantId, string ParticipantToken, int InitialRevision) participant,
        int revision, Guid productId, int quantity, string? observation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/table-order-sessions/{participant.SessionId}/items")
        {
            Content = JsonContent.Create(new { productId, quantity, observation })
        };
        request.Headers.Add("X-Table-Participant-Token", participant.ParticipantToken);
        request.Headers.Add("If-Match", $"\"{revision}\"");
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> AddWithoutRevisionAsync(HttpClient client, (Guid SessionId, Guid ParticipantId, string ParticipantToken, int InitialRevision) participant, Guid productId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/table-order-sessions/{participant.SessionId}/items")
        {
            Content = JsonContent.Create(new { productId, quantity = 1 })
        };
        request.Headers.Add("X-Table-Participant-Token", participant.ParticipantToken);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PutObservationAsync(HttpClient client, (Guid SessionId, Guid ParticipantId, string ParticipantToken, int InitialRevision) participant, int revision, string observation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/table-order-sessions/{participant.SessionId}/participants/me/observation")
        {
            Content = JsonContent.Create(new { observation })
        };
        request.Headers.Add("X-Table-Participant-Token", participant.ParticipantToken);
        request.Headers.Add("If-Match", $"\"{revision}\"");
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendParticipantAsync(HttpClient client, HttpMethod method, string path, string token, int revision)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-Table-Participant-Token", token);
        request.Headers.Add("If-Match", $"\"{revision}\"");
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> GetSessionAsync(HttpClient client, Guid sessionId, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/table-order-sessions/{sessionId}");
        request.Headers.Add("X-Table-Participant-Token", token);
        return await client.SendAsync(request);
    }

    private async Task<string> ReadQrHashAsync(Guid id)
    {
        using var scope = factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<CardapioDbContext>().DiningTables.SingleAsync(row => row.Id == id)).QrTokenHash;
    }

    private async Task<string> ReadParticipantHashAsync(Guid id)
    {
        using var scope = factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<CardapioDbContext>().TableOrderParticipants.SingleAsync(row => row.Id == id)).TokenHash;
    }

    private async Task<int> CountBasketItemsAsync(Guid participantId)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CardapioDbContext>().TableOrderItems.CountAsync(row => row.ParticipantId == participantId);
    }

    private async Task<string?> ReadParticipantObservationAsync(Guid participantId)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CardapioDbContext>().TableOrderParticipants
            .Where(row => row.Id == participantId).Select(row => row.Observation).SingleAsync();
    }

    private async Task SeedClosedAccountAsync(Guid tableId, DateTimeOffset closedAt)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        database.TableAccounts.Add(new TableAccount
        {
            DiningTableId = tableId,
            Status = TableAccountStatus.Closed,
            OpenedAt = closedAt.AddHours(-1),
            ClosedAt = closedAt,
            FinalTotalCents = 0
        });
        await database.SaveChangesAsync();
    }

    private async Task<Guid> CreateCategoryAsync(HttpClient admin)
    {
        using var response = await admin.PostAsJsonAsync("/api/categories", new { name = "Tabela produtos " + Guid.NewGuid().ToString("N") });
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return body.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CreateProductAsync(HttpClient admin, Guid categoryId, bool available)
    {
        using var response = await admin.PostAsJsonAsync("/api/products", new { name = "Produto " + Guid.NewGuid().ToString("N"), price = 1m, categoryId, available });
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return body.RootElement.GetProperty("id").GetGuid();
    }

    private async Task DeleteMenuDataAsync(Guid categoryId, params Guid[] productIds)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        database.Products.RemoveRange(await database.Products.Where(row => productIds.Contains(row.Id)).ToArrayAsync());
        await database.SaveChangesAsync();
        var category = await database.Categories.SingleOrDefaultAsync(row => row.Id == categoryId);
        if (category is not null) { database.Categories.Remove(category); await database.SaveChangesAsync(); }
    }

    private async Task DeleteTablesAsync(IEnumerable<Guid> ids)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var tables = await database.DiningTables.Where(row => ids.Contains(row.Id)).ToArrayAsync();
        foreach (var table in tables)
        {
            var accounts = await database.TableAccounts.Where(row => row.DiningTableId == table.Id).ToArrayAsync();
            var sessions = await database.TableOrderSessions.Where(row => row.DiningTableId == table.Id).ToArrayAsync();
            var participants = await database.TableOrderParticipants.Where(row => sessions.Select(session => session.Id).Contains(row.SessionId)).ToArrayAsync();
            database.TableOrderItems.RemoveRange(await database.TableOrderItems.Where(row => participants.Select(participant => participant.Id).Contains(row.ParticipantId)).ToArrayAsync());
            database.TableOrderParticipants.RemoveRange(participants);
            database.TableOrderSessions.RemoveRange(sessions);
            database.TableAccounts.RemoveRange(accounts);
        }
        database.DiningTables.RemoveRange(tables);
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
