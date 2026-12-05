using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Cardapio.Domain;
using Cardapio.Application.Security;
using Cardapio.Api.Configuration;
using Cardapio.Infrastructure.Persistence;
using Cardapio.Infrastructure.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Cardapio.IntegrationTests;

[Collection("API boundary")]
public sealed class AuthTeamContractTests(ApiTestWebApplicationFactory factory)
    : IClassFixture<ApiTestWebApplicationFactory>
{
    [Fact]
    public async Task Login_rejects_missing_or_invalid_fields_with_standard_400_envelope()
    {
        using var client = factory.CreateClient();

        foreach (var body in new object[]
        {
            new { email = "", password = "valid-password-123" },
            new { email = "not-an-email", password = "valid-password-123" },
            new { email = "owner@example.com", password = "short" },
            new { email = "owner@example.com", password = new string('x', 129) },
            new { email = "owner@example.com" }
        })
        {
            using var response = await client.PostAsJsonAsync("/api/auth/login", body);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            AssertErrorEnvelope(document.RootElement, 400, "Bad Request");
        }

        using var malformed = await client.PostAsync("/api/auth/login", new StringContent("{", System.Text.Encoding.UTF8, "application/json"));
        using var malformedBody = JsonDocument.Parse(await malformed.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        AssertErrorEnvelope(malformedBody.RootElement, 400, "Bad Request");
    }

    [Fact]
    public async Task Login_with_well_formed_unknown_credentials_returns_401_without_account_disclosure()
    {
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/login", new
        {
            email = "not-provisioned@example.com",
            password = "valid-password-123"
        });
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        AssertErrorEnvelope(document.RootElement, 401, "Unauthorized");
        Assert.DoesNotContain("not-provisioned@example.com", document.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(12)]
    [InlineData(128)]
    public async Task Login_accepts_password_length_boundaries(int passwordLength)
    {
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/login", new
        {
            email = "not-provisioned@example.com",
            password = new string('x', passwordLength)
        });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Refresh_requires_an_allowed_origin_and_a_valid_refresh_cookie()
    {
        using var client = factory.CreateClient();

        using var missingOrigin = await client.PostAsync("/api/auth/refresh", content: null);
        using var invalidCookie = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        invalidCookie.Headers.Add("Origin", "http://localhost:5173");
        invalidCookie.Headers.Add("Cookie", "refresh_token=not-a-valid-token");
        using var invalidResponse = await client.SendAsync(invalidCookie);
        using var disallowedOrigin = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        disallowedOrigin.Headers.Add("Origin", "https://attacker.example");
        using var disallowedResponse = await client.SendAsync(disallowedOrigin);

        Assert.Equal(HttpStatusCode.Forbidden, missingOrigin.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, invalidResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, disallowedResponse.StatusCode);
    }

    [Fact]
    public async Task Logout_requires_an_allowed_origin_then_clears_refresh_cookie_with_204()
    {
        using var client = factory.CreateClient();
        using var missingOrigin = await client.PostAsync("/api/auth/logout", content: null);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        request.Headers.Add("Origin", "http://localhost:5173");
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, missingOrigin.StatusCode);
        using var disallowed = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        disallowed.Headers.Add("Origin", "https://attacker.example");
        using var disallowedResponse = await client.SendAsync(disallowed);
        Assert.Equal(HttpStatusCode.Forbidden, disallowedResponse.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), value =>
            value.StartsWith("refresh_token=", StringComparison.Ordinal)
            && value.Contains("path=/api/auth", StringComparison.OrdinalIgnoreCase)
            && value.Contains("httponly", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Team_member_routes_require_bearer_authentication()
    {
        using var client = factory.CreateClient();

        using var list = await client.GetAsync("/api/team-members");
        using var create = await client.PostAsJsonAsync("/api/team-members", new
        {
            name = "New Waiter",
            email = "waiter@example.com",
            password = "valid-password-123",
            role = "WAITER"
        });

        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, create.StatusCode);
    }

    [Fact]
    public async Task Authorization_policies_enforce_each_role_allowlist()
    {
        var authorization = factory.Services.GetRequiredService<IAuthorizationService>();
        var policies = new Dictionary<string, HashSet<string>>
        {
            ["OwnerOnly"] = ["OWNER"],
            ["Managers"] = ["OWNER", "MANAGER"],
            ["TeamManagers"] = ["OWNER", "MANAGER"],
            ["Waiters"] = ["OWNER", "MANAGER", "WAITER"],
            ["Kitchen"] = ["OWNER", "MANAGER", "KITCHEN"]
        };

        foreach (var (policy, allowedRoles) in policies)
        {
            foreach (var role in new[] { "OWNER", "MANAGER", "WAITER", "KITCHEN" })
            {
                var identity = new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "test");
                var principal = new ClaimsPrincipal(identity);
                var result = await authorization.AuthorizeAsync(principal, policy);
                Assert.Equal(allowedRoles.Contains(role), result.Succeeded);
            }
        }
    }

    [Fact]
    public async Task Openapi_publishes_authentication_and_team_member_contracts()
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/docs-json");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = document.RootElement.GetProperty("paths");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(paths.TryGetProperty("/api/auth/login", out _));
        Assert.True(paths.TryGetProperty("/api/auth/refresh", out _));
        Assert.True(paths.TryGetProperty("/api/auth/logout", out _));
        Assert.True(paths.TryGetProperty("/api/team-members", out _));
    }

    [Fact]
    public async Task Login_returns_bearer_contract_and_HttpOnly_refresh_cookie()
    {
        var user = await CreateUserAsync(UserRole.Owner);
        try
        {
            using var client = factory.CreateClient();
            using var response = await client.PostAsJsonAsync("/api/auth/login", new
            {
                email = user.Email,
                password = "phase-three-password"
            });
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var body = document.RootElement;
            var cookie = response.Headers.GetValues("Set-Cookie").Single();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("accessToken").GetString()));
            Assert.Equal("Bearer", body.GetProperty("tokenType").GetString());
            Assert.Equal(900, body.GetProperty("expiresIn").GetInt32());
            Assert.Equal("OWNER", body.GetProperty("role").GetString());
            Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("path=/api/auth", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(user.PasswordHash, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            using var scope = factory.Services.CreateScope();
            var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
            var family = await database.RefreshTokenFamilies.Include(candidate => candidate.Tokens)
                .SingleAsync(candidate => candidate.UserId == user.Id);
            var refresh = Assert.Single(family.Tokens);
            Assert.Equal(TimeSpan.FromDays(30), family.AbsoluteExpiresAt - family.CreatedAt);
            Assert.Equal(TimeSpan.FromDays(7), refresh.ExpiresAt - refresh.CreatedAt);
            Assert.Equal(scope.ServiceProvider.GetRequiredService<IOpaqueTokenService>().Hash(ReadCookie(response)), refresh.TokenHash);
            Assert.DoesNotContain(ReadCookie(response), refresh.TokenHash, StringComparison.Ordinal);
        }
        finally
        {
            await DeleteUserAsync(user.Id);
        }
    }

    [Fact]
    public async Task Login_returns_same_generic_401_for_unknown_email_and_wrong_password()
    {
        var user = await CreateUserAsync(UserRole.Waiter);
        try
        {
            using var client = factory.CreateClient();
            using var unknown = await client.PostAsJsonAsync("/api/auth/login", new
            {
                email = "missing-account@example.com", password = "phase-three-password"
            });
            using var wrongPassword = await client.PostAsJsonAsync("/api/auth/login", new
            {
                email = user.Email, password = "different-password"
            });
            using var unknownBody = JsonDocument.Parse(await unknown.Content.ReadAsStringAsync());
            using var wrongPasswordBody = JsonDocument.Parse(await wrongPassword.Content.ReadAsStringAsync());

            Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
            Assert.Equal(unknownBody.RootElement.GetProperty("message").GetString(),
                wrongPasswordBody.RootElement.GetProperty("message").GetString());
        }
        finally
        {
            await DeleteUserAsync(user.Id);
        }
    }

    [Fact]
    public async Task Refresh_rotates_cookie_and_reusing_old_token_revokes_the_entire_family()
    {
        var user = await CreateUserAsync(UserRole.Waiter);
        try
        {
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
            using var login = await client.PostAsJsonAsync("/api/auth/login", new
            {
                email = user.Email,
                password = "phase-three-password"
            });
            var originalCookie = ReadCookie(login);

            using (var scope = factory.Services.CreateScope())
            {
                var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
                var family = await database.RefreshTokenFamilies.SingleAsync(candidate => candidate.UserId == user.Id);
                family.AbsoluteExpiresAt = DateTimeOffset.UtcNow.AddDays(2);
                await database.SaveChangesAsync();
            }

            using var refreshRequest = CreateRefreshRequest(originalCookie);
            using var refresh = await client.SendAsync(refreshRequest);
            var replacementCookie = ReadCookie(refresh);
            using (var scope = factory.Services.CreateScope())
            {
                var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
                var tokens = scope.ServiceProvider.GetRequiredService<IOpaqueTokenService>();
                var replacement = await database.RefreshTokens.SingleAsync(candidate => candidate.TokenHash == tokens.Hash(replacementCookie));
                var family = await database.RefreshTokenFamilies.SingleAsync(candidate => candidate.Id == replacement.FamilyId);
                Assert.Equal(family.AbsoluteExpiresAt, replacement.ExpiresAt);
            }
            using var replayRequest = CreateRefreshRequest(originalCookie);
            using var replay = await client.SendAsync(replayRequest);
            using var replacementAfterReplay = CreateRefreshRequest(replacementCookie);
            using var revokedFamily = await client.SendAsync(replacementAfterReplay);

            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
            Assert.NotEqual(originalCookie, replacementCookie);
            using var refreshBody = JsonDocument.Parse(await refresh.Content.ReadAsStringAsync());
            Assert.Equal("Bearer", refreshBody.RootElement.GetProperty("tokenType").GetString());
            Assert.Equal(900, refreshBody.RootElement.GetProperty("expiresIn").GetInt32());
            Assert.Equal("WAITER", refreshBody.RootElement.GetProperty("role").GetString());
            Assert.False(string.IsNullOrWhiteSpace(refreshBody.RootElement.GetProperty("accessToken").GetString()));
            Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, revokedFamily.StatusCode);
        }
        finally
        {
            await DeleteUserAsync(user.Id);
        }
    }

    [Fact]
    public async Task Refresh_rejects_expired_token_and_expired_absolute_family()
    {
        var user = await CreateUserAsync(UserRole.Waiter);
        try
        {
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
            using var firstLogin = await LoginAsync(client, user.Email);
            var firstCookie = ReadCookie(firstLogin);
            using (var scope = factory.Services.CreateScope())
            {
                var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
                var tokens = scope.ServiceProvider.GetRequiredService<IOpaqueTokenService>();
                var refresh = await database.RefreshTokens.SingleAsync(token => token.TokenHash == tokens.Hash(firstCookie));
                refresh.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1);
                await database.SaveChangesAsync();
            }
            using var expiredTokenRequest = CreateRefreshRequest(firstCookie);
            using var expiredTokenResponse = await client.SendAsync(expiredTokenRequest);

            using var secondLogin = await LoginAsync(client, user.Email);
            var secondCookie = ReadCookie(secondLogin);
            using (var scope = factory.Services.CreateScope())
            {
                var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
                var tokens = scope.ServiceProvider.GetRequiredService<IOpaqueTokenService>();
                var refresh = await database.RefreshTokens.Include(token => token.Family)
                    .SingleAsync(token => token.TokenHash == tokens.Hash(secondCookie));
                refresh.Family.AbsoluteExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1);
                await database.SaveChangesAsync();
            }
            using var expiredFamilyRequest = CreateRefreshRequest(secondCookie);
            using var expiredFamilyResponse = await client.SendAsync(expiredFamilyRequest);

            Assert.Equal(HttpStatusCode.Unauthorized, expiredTokenResponse.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, expiredFamilyResponse.StatusCode);
        }
        finally
        {
            await DeleteUserAsync(user.Id);
        }
    }

    [Fact]
    public async Task Logout_with_refresh_cookie_revokes_its_family()
    {
        var user = await CreateUserAsync(UserRole.Waiter);
        try
        {
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
            using var login = await LoginAsync(client, user.Email);
            var cookie = ReadCookie(login);
            using var logoutRequest = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
            logoutRequest.Headers.Add("Origin", "http://localhost:5173");
            logoutRequest.Headers.Add("Cookie", $"refresh_token={cookie}");
            using var logout = await client.SendAsync(logoutRequest);
            using var refreshRequest = CreateRefreshRequest(cookie);
            using var refresh = await client.SendAsync(refreshRequest);

            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
        }
        finally
        {
            await DeleteUserAsync(user.Id);
        }
    }

    [Theory]
    [InlineData(UserRole.Owner, HttpStatusCode.OK)]
    [InlineData(UserRole.Manager, HttpStatusCode.OK)]
    [InlineData(UserRole.Waiter, HttpStatusCode.Forbidden)]
    [InlineData(UserRole.Kitchen, HttpStatusCode.Forbidden)]
    public async Task Team_member_listing_enforces_OWNER_and_MANAGER_role_policy(UserRole role, HttpStatusCode expected)
    {
        var user = await CreateUserAsync(role);
        try
        {
            using var client = factory.CreateClient();
            using var login = await client.PostAsJsonAsync("/api/auth/login", new
            {
                email = user.Email,
                password = "phase-three-password"
            });
            using var loginDocument = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
            client.DefaultRequestHeaders.Authorization = new("Bearer", loginDocument.RootElement.GetProperty("accessToken").GetString());

            using var response = await client.GetAsync("/api/team-members");

            Assert.Equal(expected, response.StatusCode);
            if (expected == HttpStatusCode.OK)
            {
                var content = await response.Content.ReadAsStringAsync();
                Assert.DoesNotContain("PasswordHash", content, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(user.PasswordHash, content, StringComparison.Ordinal);
                using var members = JsonDocument.Parse(content);
                Assert.All(members.RootElement.EnumerateArray(), member =>
                {
                    var role = member.GetProperty("role").GetString();
                    Assert.NotNull(role);
                    Assert.Contains(role!, new[] { "MANAGER", "WAITER", "KITCHEN" });
                });
            }
        }
        finally
        {
            await DeleteUserAsync(user.Id);
        }
    }

    [Fact]
    public async Task Team_creation_rejects_OWNER_role_and_duplicate_email_with_contract_codes()
    {
        var manager = await CreateUserAsync(UserRole.Manager);
        var existing = await CreateUserAsync(UserRole.Waiter);
        try
        {
            using var client = factory.CreateClient();
            using var login = await client.PostAsJsonAsync("/api/auth/login", new
            {
                email = manager.Email,
                password = "phase-three-password"
            });
            using var loginDocument = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
            client.DefaultRequestHeaders.Authorization = new("Bearer", loginDocument.RootElement.GetProperty("accessToken").GetString());

            using var ownerResponse = await client.PostAsJsonAsync("/api/team-members", new
            {
                name = "Forbidden Owner", email = "new-owner@example.com", password = "phase-three-password", role = "OWNER"
            });
            using var duplicateResponse = await client.PostAsJsonAsync("/api/team-members", new
            {
                name = "Duplicate", email = existing.Email, password = "phase-three-password", role = "WAITER"
            });
            using var duplicateBody = JsonDocument.Parse(await duplicateResponse.Content.ReadAsStringAsync());

            Assert.Equal(HttpStatusCode.BadRequest, ownerResponse.StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);
            Assert.Equal("EMAIL_ALREADY_IN_USE", duplicateBody.RootElement.GetProperty("code").GetString());
        }
        finally
        {
            await DeleteUserAsync(manager.Id);
            await DeleteUserAsync(existing.Id);
        }
    }

    [Fact]
    public async Task Team_creation_returns_member_without_password_hash()
    {
        var manager = await CreateUserAsync(UserRole.Manager);
        var email = $"created-{Guid.NewGuid():N}@example.com";
        Guid createdId = Guid.Empty;
        try
        {
            using var client = factory.CreateClient();
            using var login = await client.PostAsJsonAsync("/api/auth/login", new
            {
                email = manager.Email,
                password = "phase-three-password"
            });
            using var loginDocument = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
            client.DefaultRequestHeaders.Authorization = new("Bearer", loginDocument.RootElement.GetProperty("accessToken").GetString());
            using var response = await client.PostAsJsonAsync("/api/team-members", new
            {
                name = "New Kitchen Member", email, password = "123456789012", role = "KITCHEN"
            });
            var content = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(content);
            createdId = document.RootElement.GetProperty("id").GetGuid();

            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.Equal(email, document.RootElement.GetProperty("email").GetString());
            Assert.Equal("KITCHEN", document.RootElement.GetProperty("role").GetString());
            Assert.False(document.RootElement.TryGetProperty("passwordHash", out _));
            Assert.DoesNotContain("123456789012", content, StringComparison.Ordinal);
        }
        finally
        {
            if (createdId != Guid.Empty)
            {
                await DeleteUserAsync(createdId);
            }
            await DeleteUserAsync(manager.Id);
        }
    }

    [Fact]
    public async Task Team_creation_rejects_invalid_name_email_password_length_and_role()
    {
        var manager = await CreateUserAsync(UserRole.Manager);
        try
        {
            using var client = factory.CreateClient();
            using var login = await client.PostAsJsonAsync("/api/auth/login", new
            {
                email = manager.Email,
                password = "phase-three-password"
            });
            using var loginDocument = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
            client.DefaultRequestHeaders.Authorization = new("Bearer", loginDocument.RootElement.GetProperty("accessToken").GetString());

            foreach (var request in new object[]
            {
                new { name = "", email = "invalid@example.com", password = "phase-three-password", role = "WAITER" },
                new { name = new string('n', 121), email = "invalid@example.com", password = "phase-three-password", role = "WAITER" },
                new { name = "Invalid", email = "not-an-email", password = "phase-three-password", role = "WAITER" },
                new { name = "Invalid", email = "invalid@example.com", password = "short-pass", role = "WAITER" },
                new { name = "Invalid", email = "invalid@example.com", password = new string('x', 129), role = "WAITER" },
                new { name = "Invalid", email = "invalid@example.com", password = "phase-three-password", role = "INVALID" }
            })
            {
                using var response = await client.PostAsJsonAsync("/api/team-members", request);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }
        }
        finally
        {
            await DeleteUserAsync(manager.Id);
        }
    }

    [Fact]
    public async Task Login_rejects_disabled_users()
    {
        var user = await CreateUserAsync(UserRole.Waiter);
        try
        {
            using (var scope = factory.Services.CreateScope())
            {
                var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
                var storedUser = await database.Users.SingleAsync(candidate => candidate.Id == user.Id);
                storedUser.IsActive = false;
                await database.SaveChangesAsync();
            }

            using var client = factory.CreateClient();
            using var response = await client.PostAsJsonAsync("/api/auth/login", new
            {
                email = user.Email,
                password = "phase-three-password"
            });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        finally
        {
            await DeleteUserAsync(user.Id);
        }
    }

    [Fact]
    public async Task Issued_access_token_stops_authenticating_after_user_is_disabled()
    {
        var user = await CreateUserAsync(UserRole.Owner);
        try
        {
            using var client = factory.CreateClient();
            using var login = await client.PostAsJsonAsync("/api/auth/login", new
            {
                email = user.Email,
                password = "phase-three-password"
            });
            using var loginDocument = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
            client.DefaultRequestHeaders.Authorization = new("Bearer", loginDocument.RootElement.GetProperty("accessToken").GetString());
            using (var scope = factory.Services.CreateScope())
            {
                var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
                var storedUser = await database.Users.SingleAsync(candidate => candidate.Id == user.Id);
                storedUser.IsActive = false;
                await database.SaveChangesAsync();
            }

            using var response = await client.GetAsync("/api/team-members");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        finally
        {
            await DeleteUserAsync(user.Id);
        }
    }

    [Fact]
    public async Task Production_logout_cookie_is_secure_and_uses_configured_same_site_policy()
    {
        using var productionFactory = new ApiTestWebApplicationFactory { EnvironmentName = "Production" };
        using var client = productionFactory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        request.Headers.Add("Origin", "http://localhost:5173");
        using var response = await client.SendAsync(request);
        var cookie = response.Headers.GetValues("Set-Cookie").Single();

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Lax", "samesite=lax", "http://localhost")]
    [InlineData("None", "samesite=none", "https://localhost")]
    public async Task Production_cookie_honors_configured_same_site_policy(string policy, string cookieValue, string baseAddress)
    {
        using var productionFactory = new ApiTestWebApplicationFactory
        {
            EnvironmentName = "Production",
            AuthCookieSameSite = policy,
            CorsOrigins = policy == "None" ? "https://cardapio.netlify.app" : "http://localhost:5173"
        };
        Assert.Equal(policy, productionFactory.Services.GetRequiredService<ApiRuntimeSettings>().AuthCookieSameSite);
        using var client = productionFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(baseAddress)
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        request.Headers.Add("Origin", policy == "None" ? "https://cardapio.netlify.app" : "http://localhost:5173");
        using var response = await client.SendAsync(request);
        var cookie = response.Headers.GetValues("Set-Cookie").Single();

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        var sameSiteAttribute = cookie.Split(';')
            .Select(part => part.Trim())
            .SingleOrDefault(part => part.StartsWith("samesite=", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(cookieValue, sameSiteAttribute);
    }

    [Fact]
    public async Task Development_owner_provisioning_is_repeatable_and_production_skips_it()
    {
        var email = $"development-owner-{Guid.NewGuid():N}@example.com";
        Guid ownerId = Guid.Empty;
        try
        {
            using (var firstFactory = new ApiTestWebApplicationFactory
                   {
                       DevelopmentOwnerEmail = email,
                       DevelopmentOwnerPassword = "phase-three-password"
                   })
            using (var client = firstFactory.CreateClient())
            {
                using var response = await client.GetAsync("/api/health");
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var scope = firstFactory.Services.CreateScope();
                var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
                var owner = await database.Users.SingleAsync(user => user.Email == email);
                ownerId = owner.Id;
                Assert.Equal(UserRole.Owner, owner.Role);
                Assert.True(owner.IsActive);
            }

            using (var secondFactory = new ApiTestWebApplicationFactory
                   {
                       DevelopmentOwnerEmail = email,
                       DevelopmentOwnerPassword = "phase-three-password"
                   })
            using (var client = secondFactory.CreateClient())
            {
                using var response = await client.GetAsync("/api/health");
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var scope = secondFactory.Services.CreateScope();
                var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
                Assert.Equal(1, await database.Users.CountAsync(user => user.Email == email));
            }

            using (var productionFactory = new ApiTestWebApplicationFactory
                   {
                       EnvironmentName = "Production",
                       DevelopmentOwnerEmail = email + ".production",
                       DevelopmentOwnerPassword = "phase-three-password"
                   })
            using (var client = productionFactory.CreateClient())
            {
                using var response = await client.GetAsync("/api/health");
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var scope = productionFactory.Services.CreateScope();
                var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
                Assert.False(await database.Users.AnyAsync(user => user.Email == email + ".production"));
            }
        }
        finally
        {
            if (ownerId != Guid.Empty)
            {
                await DeleteUserAsync(ownerId);
            }
        }
    }

    [Theory]
    [InlineData(11)]
    [InlineData(129)]
    public void Development_owner_provisioning_rejects_passwords_outside_contract(int passwordLength)
    {
        using var invalidFactory = new ApiTestWebApplicationFactory
        {
            DevelopmentOwnerEmail = $"invalid-owner-{Guid.NewGuid():N}@example.com",
            DevelopmentOwnerPassword = new string('x', passwordLength)
        };

        var exception = Record.Exception(() => invalidFactory.CreateClient());

        Assert.NotNull(exception);
        Assert.Contains("DevelopmentOwner:Email/Password", exception!.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(new string('x', passwordLength), exception.ToString(), StringComparison.Ordinal);
    }

    private async Task<User> CreateUserAsync(UserRole role)
    {
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var user = new User
        {
            Name = $"Phase 3 {role}",
            Email = $"phase3-{Guid.NewGuid():N}@example.com",
            Role = role,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        user.PasswordHash = scope.ServiceProvider.GetRequiredService<PasswordHashingService>()
            .Hash(user, "phase-three-password");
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

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string email) =>
        client.PostAsJsonAsync("/api/auth/login", new { email, password = "phase-three-password" });

    private static string ReadCookie(HttpResponseMessage response) => response.Headers.GetValues("Set-Cookie")
        .Single().Split(';', 2)[0]["refresh_token=".Length..];

    private static void AssertErrorEnvelope(JsonElement error, int statusCode, string errorName)
    {
        Assert.Equal(statusCode, error.GetProperty("statusCode").GetInt32());
        Assert.True(error.GetProperty("message").ValueKind == JsonValueKind.String);
        Assert.Equal(errorName, error.GetProperty("error").GetString());
    }
}
