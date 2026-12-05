using System.Net;
using System.Net.Http.Json;
using Cardapio.Domain;
using Cardapio.Infrastructure.Persistence;
using Cardapio.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Cardapio.IntegrationTests;

[Collection("API boundary")]
public sealed class RefreshConcurrencyBaselineTests(ApiTestWebApplicationFactory factory)
    : IClassFixture<ApiTestWebApplicationFactory>
{
    [Fact]
    public async Task Concurrent_refreshes_with_the_same_cookie_revoke_the_rotated_family()
    {
        var user = await CreateUserAsync();
        try
        {
            using var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
            {
                HandleCookies = false
            });
            using var login = await client.PostAsJsonAsync("/api/auth/login", new
            {
                email = user.Email,
                password = "phase-zero-password"
            });
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            var originalCookie = ReadCookie(login);

            var refreshes = await Task.WhenAll(
                SendRefreshAsync(client, originalCookie),
                SendRefreshAsync(client, originalCookie));
            using var first = refreshes[0];
            using var second = refreshes[1];

            Assert.Equal(1, refreshes.Count(response => response.StatusCode == HttpStatusCode.OK));
            Assert.Equal(1, refreshes.Count(response => response.StatusCode == HttpStatusCode.Unauthorized));

            var successfulRefresh = refreshes.Single(response => response.StatusCode == HttpStatusCode.OK);
            var replacementCookie = ReadCookie(successfulRefresh);
            Assert.NotEqual(originalCookie, replacementCookie);

            using var replayAfterRace = await SendRefreshAsync(client, replacementCookie);
            Assert.Equal(HttpStatusCode.Unauthorized, replayAfterRace.StatusCode);
        }
        finally
        {
            await DeleteUserAsync(user.Id);
        }
    }

    private async Task<User> CreateUserAsync()
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var user = new User
        {
            Name = "Phase 0 refresh race",
            Email = $"phase0-refresh-{Guid.NewGuid():N}@example.com",
            Role = UserRole.Waiter,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        user.PasswordHash = scope.ServiceProvider.GetRequiredService<PasswordHashingService>()
            .Hash(user, "phase-zero-password");
        database.Users.Add(user);
        await database.SaveChangesAsync();
        return user;
    }

    private async Task DeleteUserAsync(Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var user = await database.Users.Include(candidate => candidate.RefreshTokenFamilies)
            .ThenInclude(family => family.Tokens).SingleOrDefaultAsync(candidate => candidate.Id == userId);
        if (user is null)
        {
            return;
        }

        var tokens = user.RefreshTokenFamilies.SelectMany(family => family.Tokens).ToArray();
        foreach (var token in tokens)
        {
            token.ReplacedByToken = null;
        }
        database.RefreshTokens.RemoveRange(tokens);
        database.RefreshTokenFamilies.RemoveRange(user.RefreshTokenFamilies);
        database.Users.Remove(user);
        await database.SaveChangesAsync();
    }

    private static HttpRequestMessage CreateRefreshRequest(string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        request.Headers.Add("Origin", "http://localhost:5173");
        request.Headers.Add("Cookie", $"refresh_token={token}");
        return request;
    }

    private static async Task<HttpResponseMessage> SendRefreshAsync(HttpClient client, string token)
    {
        using var request = CreateRefreshRequest(token);
        return await client.SendAsync(request);
    }

    private static string ReadCookie(HttpResponseMessage response) => response.Headers.GetValues("Set-Cookie")
        .Single().Split(';', 2)[0]["refresh_token=".Length..];
}
