using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cardapio.Domain;
using Cardapio.Application.Security;
using Cardapio.Infrastructure.Persistence;
using Cardapio.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Cardapio.IntegrationTests;

[Collection("API boundary")]
public sealed class OrdersContractTests(ApiTestWebApplicationFactory factory) : IClassFixture<ApiTestWebApplicationFactory>
{
    [Fact]
    public async Task Create_order_accepts_inclusive_name_item_and_quantity_boundaries_and_freezes_product_snapshots()
    {
        var manager = await CreateUserAsync(UserRole.Manager);
        using var admin = await AuthenticatedClientAsync(manager);
        var (categoryId, productId) = await CreateProductAsync("Snapshot before", 2.50m);
        var orderIds = new List<Guid>();
        try
        {
            var request = new
            {
                customerName = new string('C', 120),
                items = Enumerable.Range(0, 50).Select(_ => new { productId, quantity = 99 }).ToArray()
            };
            using var created = await factory.CreateClient().PostAsJsonAsync("/api/orders", request);
            using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var root = body.RootElement;
            var orderId = root.GetProperty("id").GetGuid();
            orderIds.Add(orderId);
            Assert.Equal(new string('C', 120), root.GetProperty("customerName").GetString());
            Assert.Equal("PENDING_WAITRESS", root.GetProperty("status").GetString());
            Assert.Equal(1_237_500, root.GetProperty("totalCents").GetInt32());
            Assert.Equal(50, root.GetProperty("items").GetArrayLength());
            Assert.Equal(2.50m, root.GetProperty("items")[0].GetProperty("unitPrice").GetDecimal());
            Assert.Equal(99, root.GetProperty("items")[0].GetProperty("quantity").GetInt32());
            var trackingToken = root.GetProperty("trackingToken").GetString();
            Assert.False(string.IsNullOrWhiteSpace(trackingToken));

            using (var scope = factory.Services.CreateScope())
            {
                var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
                var product = await database.Products.SingleAsync(item => item.Id == productId);
                product.Name = "Snapshot after";
                product.PriceCents = 9_999;
                await database.SaveChangesAsync();

                var stored = await database.Orders.Include(item => item.Items).SingleAsync(item => item.Id == orderId);
                Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(trackingToken!))), stored.TrackingTokenHash);
                var storedItem = stored.Items.First();
                Assert.Equal("Snapshot before", storedItem.ProductNameSnapshot);
                Assert.Equal(250, storedItem.UnitPriceCents);
                Assert.Null(stored.DiningTableId);
                Assert.Null(stored.TableAccountId);
            }

            using var tracking = new HttpRequestMessage(HttpMethod.Get, $"/api/orders/{orderId}/tracking");
            tracking.Headers.Add("X-Order-Tracking-Token", trackingToken);
            using var tracked = await factory.CreateClient().SendAsync(tracking);
            using var trackedBody = JsonDocument.Parse(await tracked.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, tracked.StatusCode);
            Assert.Equal(250, trackedBody.RootElement.GetProperty("items")[0].GetProperty("unitPriceCents").GetInt32());
            Assert.Equal("Snapshot before", trackedBody.RootElement.GetProperty("items")[0].GetProperty("productName").GetString());
            Assert.False(trackedBody.RootElement.TryGetProperty("trackingToken", out _));
        }
        finally
        {
            await DeleteOrdersAsync(orderIds);
            await DeleteProductAsync(categoryId, productId);
            await DeleteUserAsync(manager.Id);
        }
    }

    [Fact]
    public async Task Create_order_rejects_invalid_name_item_count_quantity_products_and_total_with_contract_status()
    {
        var (categoryId, productId) = await CreateProductAsync("Valid", 1m);
        var client = factory.CreateClient();
        try
        {
            foreach (var name in new[] { "", " ", new string('N', 121) })
            {
                using var invalid = await client.PostAsJsonAsync("/api/orders", new
                {
                    customerName = name,
                    items = new[] { new { productId, quantity = 1 } }
                });
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            }

            using var missingName = await client.PostAsJsonAsync("/api/orders", new
            {
                items = new[] { new { productId, quantity = 1 } }
            });
            using var missingItems = await client.PostAsJsonAsync("/api/orders", new { customerName = "C" });
            using var nullProductId = await client.PostAsJsonAsync("/api/orders", new
            {
                customerName = "C",
                items = new[] { new { productId = (Guid?)null, quantity = (int?)1 } }
            });
            using var nullQuantity = await client.PostAsJsonAsync("/api/orders", new
            {
                customerName = "C",
                items = new[] { new { productId = (Guid?)productId, quantity = (int?)null } }
            });
            Assert.Equal(HttpStatusCode.BadRequest, missingName.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, missingItems.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, nullProductId.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, nullQuantity.StatusCode);

            foreach (var items in new[]
            {
                Array.Empty<object>(),
                Enumerable.Repeat<object>(new { productId, quantity = 1 }, 51).ToArray()
            })
            {
                using var invalid = await client.PostAsJsonAsync("/api/orders", new { customerName = "Cliente", items });
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            }

            foreach (var quantity in new[] { 0, -1, 100 })
            {
                using var invalid = await client.PostAsJsonAsync("/api/orders", new
                {
                    customerName = "Cliente",
                    items = new[] { new { productId, quantity } }
                });
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            }

            using var unknownProduct = await client.PostAsJsonAsync("/api/orders", new
            {
                customerName = "Cliente",
                items = new[] { new { productId = Guid.NewGuid(), quantity = 1 } }
            });
            Assert.Equal(HttpStatusCode.BadRequest, unknownProduct.StatusCode);

            using (var scope = factory.Services.CreateScope())
            {
                var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
                var product = await database.Products.SingleAsync(item => item.Id == productId);
                product.Available = false;
                await database.SaveChangesAsync();
            }
            using var unavailable = await client.PostAsJsonAsync("/api/orders", new
            {
                customerName = "Cliente",
                items = new[] { new { productId, quantity = 1 } }
            });
            using var unavailableBody = JsonDocument.Parse(await unavailable.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.BadRequest, unavailable.StatusCode);
            Assert.Contains(productId, unavailableBody.RootElement.GetProperty("unavailableProductIds").EnumerateArray().Select(value => value.GetGuid()));

            using (var scope = factory.Services.CreateScope())
            {
                var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
                var product = await database.Products.SingleAsync(item => item.Id == productId);
                product.Available = true;
                product.PriceCents = 21_720_542;
                await database.SaveChangesAsync();
            }
            using var overflow = await client.PostAsJsonAsync("/api/orders", new
            {
                customerName = "Cliente",
                items = new[] { new { productId, quantity = 99 } }
            });
            Assert.Equal((HttpStatusCode)422, overflow.StatusCode);

            using (var scope = factory.Services.CreateScope())
            {
                var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
                var product = await database.Products.SingleAsync(item => item.Id == productId);
                product.PriceCents = 100;
                product.DeletedAt = DateTimeOffset.UtcNow;
                await database.SaveChangesAsync();
            }
            using var deleted = await client.PostAsJsonAsync("/api/orders", new
            {
                customerName = "Cliente",
                items = new[] { new { productId, quantity = 1 } }
            });
            Assert.Equal(HttpStatusCode.BadRequest, deleted.StatusCode);
        }
        finally
        {
            await DeleteProductAsync(categoryId, productId);
        }
    }

    [Fact]
    public async Task Tracking_requires_the_exact_token_and_an_order_id_alone_does_not_authorize_access()
    {
        var (categoryId, productId) = await CreateProductAsync("Tracking", 3m);
        var response = await factory.CreateClient().PostAsJsonAsync("/api/orders", new
        {
            customerName = "C",
            items = new[] { new { productId, quantity = 1 } }
        });
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var orderId = body.RootElement.GetProperty("id").GetGuid();
        var token = body.RootElement.GetProperty("trackingToken").GetString();
        try
        {
            using var noToken = await factory.CreateClient().GetAsync($"/api/orders/{orderId}/tracking");
            Assert.Equal(HttpStatusCode.Unauthorized, noToken.StatusCode);
            using var wrongTokenRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/orders/{orderId}/tracking");
            wrongTokenRequest.Headers.Add("X-Order-Tracking-Token", "not-the-token");
            using var wrongToken = await factory.CreateClient().SendAsync(wrongTokenRequest);
            Assert.Equal(HttpStatusCode.Unauthorized, wrongToken.StatusCode);
            using var validTokenRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/orders/{orderId}/tracking");
            validTokenRequest.Headers.Add("X-Order-Tracking-Token", token);
            using var validToken = await factory.CreateClient().SendAsync(validTokenRequest);
            Assert.Equal(HttpStatusCode.OK, validToken.StatusCode);
        }
        finally
        {
            await DeleteOrdersAsync([orderId]);
            await DeleteProductAsync(categoryId, productId);
        }
    }

    [Fact]
    public async Task Order_status_transitions_enforce_roles_timestamps_and_terminal_states()
    {
        var (categoryId, productId) = await CreateProductAsync("Transitions", 5m);
        var waiter = await CreateUserAsync(UserRole.Waiter);
        var kitchen = await CreateUserAsync(UserRole.Kitchen);
        var manager = await CreateUserAsync(UserRole.Manager);
        using var waiterClient = await AuthenticatedClientAsync(waiter);
        using var kitchenClient = await AuthenticatedClientAsync(kitchen);
        using var managerClient = await AuthenticatedClientAsync(manager);
        var orderId = await CreateOrderAsync(productId);
        try
        {
            using var kitchenCannotApprove = await kitchenClient.PatchAsJsonAsync($"/api/orders/{orderId}/status", new { status = "SENT_TO_KITCHEN" });
            Assert.Equal(HttpStatusCode.Forbidden, kitchenCannotApprove.StatusCode);
            using var approved = await waiterClient.PatchAsJsonAsync($"/api/orders/{orderId}/status", new { status = "SENT_TO_KITCHEN" });
            using var approvedBody = JsonDocument.Parse(await approved.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
            Assert.Equal(waiter.Id, approvedBody.RootElement.GetProperty("approvedByUserId").GetGuid());
            Assert.Equal("WAITER", approvedBody.RootElement.GetProperty("approvedByRole").GetString());
            Assert.True(approvedBody.RootElement.GetProperty("approvedAt").GetDateTimeOffset() > DateTimeOffset.MinValue);

            using var waiterCannotStart = await waiterClient.PatchAsJsonAsync($"/api/orders/{orderId}/status", new { status = "PREPARING" });
            Assert.Equal(HttpStatusCode.Forbidden, waiterCannotStart.StatusCode);
            using var preparing = await kitchenClient.PatchAsJsonAsync($"/api/orders/{orderId}/status", new { status = "PREPARING" });
            Assert.Equal(HttpStatusCode.OK, preparing.StatusCode);
            using var waiterCannotSeePreparing = await waiterClient.GetAsync($"/api/orders/{orderId}");
            Assert.Equal(HttpStatusCode.NotFound, waiterCannotSeePreparing.StatusCode);
            using var kitchenCanSeePreparing = await kitchenClient.GetAsync($"/api/orders/{orderId}");
            Assert.Equal(HttpStatusCode.OK, kitchenCanSeePreparing.StatusCode);
            using var ready = await managerClient.PatchAsJsonAsync($"/api/orders/{orderId}/status", new { status = "READY" });
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
            using var kitchenCannotSeeReady = await kitchenClient.GetAsync($"/api/orders/{orderId}");
            Assert.Equal(HttpStatusCode.NotFound, kitchenCannotSeeReady.StatusCode);
            using var managerCannotDeliver = await managerClient.PatchAsJsonAsync($"/api/orders/{orderId}/status", new { status = "DELIVERED" });
            Assert.Equal(HttpStatusCode.Forbidden, managerCannotDeliver.StatusCode);
            using var delivered = await waiterClient.PatchAsJsonAsync($"/api/orders/{orderId}/status", new { status = "DELIVERED" });
            Assert.Equal(HttpStatusCode.OK, delivered.StatusCode);
            using var waiterCannotSeeDelivered = await waiterClient.GetAsync($"/api/orders/{orderId}");
            Assert.Equal(HttpStatusCode.NotFound, waiterCannotSeeDelivered.StatusCode);
            using var terminal = await waiterClient.PatchAsJsonAsync($"/api/orders/{orderId}/status", new { status = "CANCELLED" });
            Assert.Equal(HttpStatusCode.Conflict, terminal.StatusCode);
        }
        finally
        {
            await DeleteOrdersAsync([orderId]);
            await DeleteProductAsync(categoryId, productId);
            await DeleteUserAsync(waiter.Id);
            await DeleteUserAsync(kitchen.Id);
            await DeleteUserAsync(manager.Id);
        }
    }

    [Fact]
    public async Task Owner_can_approve_and_cancel_an_order_through_the_staff_transition_matrix()
    {
        var (categoryId, productId) = await CreateProductAsync("Owner transition", 1m);
        var owner = await CreateUserAsync(UserRole.Owner);
        using var ownerClient = await AuthenticatedClientAsync(owner);
        var orderId = await CreateOrderAsync(productId);
        try
        {
            using var approved = await ownerClient.PatchAsJsonAsync($"/api/orders/{orderId}/status", new { status = "SENT_TO_KITCHEN" });
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
            using var cancelled = await ownerClient.PatchAsJsonAsync($"/api/orders/{orderId}/status", new { status = "CANCELLED" });
            Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        }
        finally
        {
            await DeleteOrdersAsync([orderId]);
            await DeleteProductAsync(categoryId, productId);
            await DeleteUserAsync(owner.Id);
        }
    }

    [Fact]
    public async Task Participant_cancellation_requires_the_creator_token_and_is_rejected_after_preparing()
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var tokenService = scope.ServiceProvider.GetRequiredService<IOpaqueTokenService>();
        var table = new DiningTable { Label = $"Cancellation {Guid.NewGuid():N}", QrTokenHash = new string('a', 64) };
        var account = new TableAccount { DiningTable = table, Status = TableAccountStatus.Open, OpenedAt = DateTimeOffset.UtcNow };
        var session = new TableOrderSession { DiningTable = table, TableAccount = account, CreatedAt = DateTimeOffset.UtcNow };
        const string ownerToken = "participant-owner-token";
        const string otherToken = "participant-other-token";
        var owner = new TableOrderParticipant { Session = session, Name = "Pessoa A", TokenHash = tokenService.Hash(ownerToken), JoinedAt = DateTimeOffset.UtcNow };
        var other = new TableOrderParticipant { Session = session, Name = "Pessoa B", TokenHash = tokenService.Hash(otherToken), JoinedAt = DateTimeOffset.UtcNow };
        var ownOrder = new Order
        {
            CustomerName = null,
            DiningTable = table,
            TableAccount = account,
            Session = session,
            Participant = owner,
            Status = OrderStatus.PendingWaitress,
            SubtotalCents = 100,
            TotalCents = 100,
            CreatedAt = DateTimeOffset.UtcNow
        };
        var otherOrder = new Order
        {
            DiningTable = table,
            TableAccount = account,
            Session = session,
            Participant = other,
            Status = OrderStatus.Preparing,
            SubtotalCents = 100,
            TotalCents = 100,
            CreatedAt = DateTimeOffset.UtcNow,
            PreparingAt = DateTimeOffset.UtcNow
        };
        database.Orders.AddRange(ownOrder, otherOrder);
        await database.SaveChangesAsync();
        try
        {
            using var mismatchedToken = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{ownOrder.Id}/participant-cancellation");
            mismatchedToken.Headers.Add("X-Table-Participant-Token", otherToken);
            using var forbidden = await factory.CreateClient().SendAsync(mismatchedToken);
            Assert.Equal(HttpStatusCode.Unauthorized, forbidden.StatusCode);

            using var validRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{ownOrder.Id}/participant-cancellation");
            validRequest.Headers.Add("X-Table-Participant-Token", ownerToken);
            using var cancelled = await factory.CreateClient().SendAsync(validRequest);
            using var cancelledBody = JsonDocument.Parse(await cancelled.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
            Assert.Equal("CANCELLED", cancelledBody.RootElement.GetProperty("status").GetString());

            using var preparingRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{otherOrder.Id}/participant-cancellation");
            preparingRequest.Headers.Add("X-Table-Participant-Token", otherToken);
            using var conflict = await factory.CreateClient().SendAsync(preparingRequest);
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        }
        finally
        {
            await DeleteOrdersAsync([ownOrder.Id, otherOrder.Id]);
            using var cleanup = factory.Services.CreateScope();
            var cleanDb = cleanup.ServiceProvider.GetRequiredService<CardapioDbContext>();
            cleanDb.TableOrderParticipants.RemoveRange(await cleanDb.TableOrderParticipants
                .Where(item => item.SessionId == session.Id).ToArrayAsync());
            cleanDb.TableOrderSessions.Remove(await cleanDb.TableOrderSessions.SingleAsync(item => item.Id == session.Id));
            cleanDb.TableAccounts.Remove(await cleanDb.TableAccounts.SingleAsync(item => item.Id == account.Id));
            cleanDb.DiningTables.Remove(await cleanDb.DiningTables.SingleAsync(item => item.Id == table.Id));
            await cleanDb.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Order_cancellation_is_allowed_only_before_preparing_and_concurrent_transition_has_one_winner()
    {
        var (categoryId, productId) = await CreateProductAsync("Cancellation", 2m);
        var waiter = await CreateUserAsync(UserRole.Waiter);
        var kitchen = await CreateUserAsync(UserRole.Kitchen);
        using var waiterClient = await AuthenticatedClientAsync(waiter);
        using var kitchenClient = await AuthenticatedClientAsync(kitchen);
        var pendingId = await CreateOrderAsync(productId);
        var competingId = await CreateOrderAsync(productId);
        var concurrentId = await CreateOrderAsync(productId);
        try
        {
            using var cancelledPending = await waiterClient.PatchAsJsonAsync($"/api/orders/{pendingId}/status", new { status = "CANCELLED" });
            Assert.Equal(HttpStatusCode.OK, cancelledPending.StatusCode);

            using var approved = await waiterClient.PatchAsJsonAsync($"/api/orders/{competingId}/status", new { status = "SENT_TO_KITCHEN" });
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
            using var kitchenCancellationDenied = await kitchenClient.PatchAsJsonAsync($"/api/orders/{competingId}/status", new { status = "CANCELLED" });
            Assert.Equal(HttpStatusCode.Forbidden, kitchenCancellationDenied.StatusCode);
            using var cancelledSent = await waiterClient.PatchAsJsonAsync($"/api/orders/{competingId}/status", new { status = "CANCELLED" });
            Assert.Equal(HttpStatusCode.OK, cancelledSent.StatusCode);

            var attempts = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
                waiterClient.PatchAsJsonAsync($"/api/orders/{concurrentId}/status", new { status = "SENT_TO_KITCHEN" })));
            Assert.Single(attempts, response => response.StatusCode == HttpStatusCode.Conflict);
            Assert.Single(attempts, response => response.StatusCode == HttpStatusCode.OK);
            foreach (var attempt in attempts) attempt.Dispose();

            using var malformed = await waiterClient.PatchAsJsonAsync($"/api/orders/{competingId}/status", new { status = "UNKNOWN" });
            Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        }
        finally
        {
            await DeleteOrdersAsync([pendingId, competingId, concurrentId]);
            await DeleteProductAsync(categoryId, productId);
            await DeleteUserAsync(waiter.Id);
            await DeleteUserAsync(kitchen.Id);
        }
    }

    [Fact]
    public async Task Summary_uses_inclusive_from_exclusive_to_and_approvals_are_grouped_by_waiter()
    {
        var manager = await CreateUserAsync(UserRole.Manager);
        var waiter = await CreateUserAsync(UserRole.Waiter);
        using var managerClient = await AuthenticatedClientAsync(manager);
        using var waiterClient = await AuthenticatedClientAsync(waiter);
        var from = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var to = from.AddDays(1);
        var inRange = new Order
        {
            CustomerName = "Métrica",
            Status = OrderStatus.Ready,
            SubtotalCents = 500,
            TotalCents = 500,
            CreatedAt = from,
            ApprovedAt = from.AddSeconds(1),
            ApprovedByUserId = waiter.Id,
            ApprovedByRole = UserRole.Waiter,
            PreparingAt = from.AddSeconds(3),
            ReadyAt = from.AddSeconds(7)
        };
        var cancelled = new Order
        {
            CustomerName = "Cancelado",
            Status = OrderStatus.Cancelled,
            SubtotalCents = 500,
            TotalCents = 500,
            CreatedAt = from.AddHours(2),
            CancelledAt = from.AddHours(2)
        };
        var exactlyAtTo = new Order
        {
            CustomerName = "Limite",
            Status = OrderStatus.PendingWaitress,
            SubtotalCents = 500,
            TotalCents = 500,
            CreatedAt = to
        };
        var orderIds = new[] { inRange.Id, cancelled.Id, exactlyAtTo.Id };
        try
        {
            using (var scope = factory.Services.CreateScope())
            {
                var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
                database.Orders.AddRange(inRange, cancelled, exactlyAtTo);
                await database.SaveChangesAsync();
            }

            var rangeQuery = $"?from={Uri.EscapeDataString(from.ToString("O"))}&to={Uri.EscapeDataString(to.ToString("O"))}";
            using var summaryResponse = await managerClient.GetAsync("/api/orders/summary" + rangeQuery);
            using var summary = JsonDocument.Parse(await summaryResponse.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, summaryResponse.StatusCode);
            Assert.Equal(2, summary.RootElement.GetProperty("totalOrders").GetInt32());
            Assert.Equal(1000d, summary.RootElement.GetProperty("averageApprovalTimeMs").GetDouble());
            Assert.Equal(2000d, summary.RootElement.GetProperty("averageQueueTimeMs").GetDouble());
            Assert.Equal(4000d, summary.RootElement.GetProperty("averagePreparationTimeMs").GetDouble());
            Assert.True(summary.RootElement.GetProperty("pendingApprovalCount").GetInt32() >= 1,
                "Queue counts include orders outside the selected time range.");

            using var approvalsResponse = await managerClient.GetAsync("/api/orders/approvals/summary" + rangeQuery);
            using var approvals = JsonDocument.Parse(await approvalsResponse.Content.ReadAsStringAsync());
            Assert.Equal(1, approvals.RootElement.GetProperty("totalApprovals").GetInt32());
            var approval = Assert.Single(approvals.RootElement.GetProperty("approvals").EnumerateArray());
            Assert.Equal(waiter.Id, approval.GetProperty("waiterId").GetGuid());
            Assert.Equal(1, approval.GetProperty("approvals").GetInt32());

            using var nullSamplesResponse = await managerClient.GetAsync("/api/orders/summary?from=2025-01-01T00%3A00%3A00Z&to=2025-01-02T00%3A00%3A00Z");
            using var nullSamples = JsonDocument.Parse(await nullSamplesResponse.Content.ReadAsStringAsync());
            Assert.Null(nullSamples.RootElement.GetProperty("averageApprovalTimeMs").GetString());

            using var deniedSummary = await waiterClient.GetAsync("/api/orders/summary" + rangeQuery);
            Assert.Equal(HttpStatusCode.Forbidden, deniedSummary.StatusCode);

            foreach (var query in new[]
            {
                "?from=2026-01-01T00%3A00%3A00Z",
                "?from=2026-01-01T00%3A00%3A00&to=2026-01-02T00%3A00%3A00Z",
                "?from=2026-01-02T00%3A00%3A00Z&to=2026-01-01T00%3A00%3A00Z"
            })
            {
                using var invalid = await managerClient.GetAsync("/api/orders/summary" + query);
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            }

            using var defaultPeriodResponse = await managerClient.GetAsync("/api/orders/summary");
            using var defaultPeriod = JsonDocument.Parse(await defaultPeriodResponse.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, defaultPeriodResponse.StatusCode);
            var defaultFrom = defaultPeriod.RootElement.GetProperty("from").GetDateTimeOffset();
            var defaultTo = defaultPeriod.RootElement.GetProperty("to").GetDateTimeOffset();
            var businessDate = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,
                TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo")).Date;
            Assert.Equal(businessDate, TimeZoneInfo.ConvertTime(defaultFrom,
                TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo")).Date);
            Assert.Equal(TimeSpan.FromDays(1), defaultTo - defaultFrom);
        }
        finally
        {
            await DeleteOrdersAsync(orderIds);
            await DeleteUserAsync(manager.Id);
            await DeleteUserAsync(waiter.Id);
        }
    }

    [Fact]
    public async Task Order_list_visibility_is_limited_to_each_role_queue_and_openapi_publishes_order_routes()
    {
        var (categoryId, productId) = await CreateProductAsync("Visibility", 1m);
        var waiter = await CreateUserAsync(UserRole.Waiter);
        var kitchen = await CreateUserAsync(UserRole.Kitchen);
        var manager = await CreateUserAsync(UserRole.Manager);
        using var waiterClient = await AuthenticatedClientAsync(waiter);
        using var kitchenClient = await AuthenticatedClientAsync(kitchen);
        using var managerClient = await AuthenticatedClientAsync(manager);
        var orderId = await CreateOrderAsync(productId);
        try
        {
            using var waiterQueue = await waiterClient.GetAsync("/api/orders");
            using var waiterBody = JsonDocument.Parse(await waiterQueue.Content.ReadAsStringAsync());
            Assert.Contains(waiterBody.RootElement.EnumerateArray(), item => item.GetProperty("id").GetGuid() == orderId);
            using var kitchenQueue = await kitchenClient.GetAsync("/api/orders");
            using var kitchenBody = JsonDocument.Parse(await kitchenQueue.Content.ReadAsStringAsync());
            Assert.DoesNotContain(kitchenBody.RootElement.EnumerateArray(), item => item.GetProperty("id").GetGuid() == orderId);
            using var managerQueue = await managerClient.GetAsync("/api/orders");
            using var managerBody = JsonDocument.Parse(await managerQueue.Content.ReadAsStringAsync());
            var managerOrder = Assert.Single(managerBody.RootElement.EnumerateArray(), item => item.GetProperty("id").GetGuid() == orderId);
            Assert.False(managerOrder.TryGetProperty("trackingToken", out _));

            using var managerDetail = await managerClient.GetAsync($"/api/orders/{orderId}");
            using var managerDetailBody = JsonDocument.Parse(await managerDetail.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, managerDetail.StatusCode);
            Assert.False(managerDetailBody.RootElement.TryGetProperty("trackingToken", out _));

            using var publicDetail = await factory.CreateClient().GetAsync($"/api/orders/{orderId}");
            Assert.Equal(HttpStatusCode.Unauthorized, publicDetail.StatusCode);
            using var openapi = await factory.CreateClient().GetAsync("/docs-json");
            using var document = JsonDocument.Parse(await openapi.Content.ReadAsStringAsync());
            var paths = document.RootElement.GetProperty("paths");
            Assert.True(paths.TryGetProperty("/api/orders", out _));
            Assert.True(paths.TryGetProperty("/api/orders/{id}/tracking", out _));
            Assert.True(paths.TryGetProperty("/api/orders/{id}/status", out _));
            Assert.True(paths.TryGetProperty("/api/orders/{id}/participant-cancellation", out _));
            Assert.True(paths.TryGetProperty("/api/orders/summary", out _));
            Assert.True(paths.TryGetProperty("/api/orders/approvals/summary", out _));
            var trackingOperation = paths.GetProperty("/api/orders/{id}/tracking").GetProperty("get");
            Assert.Contains(trackingOperation.GetProperty("parameters").EnumerateArray(), parameter =>
                parameter.GetProperty("name").GetString() == "X-Order-Tracking-Token"
                && parameter.GetProperty("in").GetString() == "header");
        }
        finally
        {
            await DeleteOrdersAsync([orderId]);
            await DeleteProductAsync(categoryId, productId);
            await DeleteUserAsync(waiter.Id);
            await DeleteUserAsync(kitchen.Id);
            await DeleteUserAsync(manager.Id);
        }
    }

    private async Task<User> CreateUserAsync(UserRole role)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var user = new User { Name = $"Orders {role}", Email = $"orders-{Guid.NewGuid():N}@example.com", Role = role, CreatedAt = DateTimeOffset.UtcNow };
        user.PasswordHash = scope.ServiceProvider.GetRequiredService<PasswordHashingService>().Hash(user, "orders-contract-password");
        database.Users.Add(user);
        await database.SaveChangesAsync();
        return user;
    }

    private async Task<HttpClient> AuthenticatedClientAsync(User user)
    {
        var client = factory.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { email = user.Email, password = "orders-contract-password" });
        using var body = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", body.RootElement.GetProperty("accessToken").GetString());
        return client;
    }

    private async Task<(Guid CategoryId, Guid ProductId)> CreateProductAsync(string name, decimal price)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var category = new Category { Name = $"Orders {Guid.NewGuid():N}", CreatedAt = DateTimeOffset.UtcNow };
        var product = new Product { Category = category, Name = name, PriceCents = (int)(price * 100), CreatedAt = DateTimeOffset.UtcNow };
        database.Products.Add(product);
        await database.SaveChangesAsync();
        return (category.Id, product.Id);
    }

    private async Task<Guid> CreateOrderAsync(Guid productId)
    {
        using var response = await factory.CreateClient().PostAsJsonAsync("/api/orders", new
        {
            customerName = "Cliente",
            items = new[] { new { productId, quantity = 1 } }
        });
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return body.RootElement.GetProperty("id").GetGuid();
    }

    private async Task DeleteOrdersAsync(IEnumerable<Guid> orderIds)
    {
        var ids = orderIds.ToArray();
        if (ids.Length == 0) return;
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        database.OrderItems.RemoveRange(await database.OrderItems.Where(item => ids.Contains(item.OrderId)).ToArrayAsync());
        database.Orders.RemoveRange(await database.Orders.Where(item => ids.Contains(item.Id)).ToArrayAsync());
        await database.SaveChangesAsync();
    }

    private async Task DeleteProductAsync(Guid categoryId, Guid productId)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var product = await database.Products.SingleOrDefaultAsync(item => item.Id == productId);
        if (product is not null) database.Products.Remove(product);
        var category = await database.Categories.SingleOrDefaultAsync(item => item.Id == categoryId);
        if (category is not null) database.Categories.Remove(category);
        await database.SaveChangesAsync();
    }

    private async Task DeleteUserAsync(Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var user = await database.Users.Include(item => item.RefreshTokenFamilies).ThenInclude(family => family.Tokens)
            .SingleOrDefaultAsync(item => item.Id == userId);
        if (user is null) return;
        var tokens = user.RefreshTokenFamilies.SelectMany(family => family.Tokens).ToArray();
        foreach (var token in tokens) token.ReplacedByToken = null;
        database.RefreshTokens.RemoveRange(tokens);
        database.RefreshTokenFamilies.RemoveRange(user.RefreshTokenFamilies);
        database.Users.Remove(user);
        await database.SaveChangesAsync();
    }
}
