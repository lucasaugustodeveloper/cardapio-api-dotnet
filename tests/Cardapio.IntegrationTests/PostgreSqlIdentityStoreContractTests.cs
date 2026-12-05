using Cardapio.Application.Identity;
using Cardapio.Domain;
using Cardapio.Infrastructure.PostgreSql.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Cardapio.IntegrationTests;

[Collection("PostgreSQL integration")]
public sealed class PostgreSqlIdentityStoreContractTests(PostgreSqlIdentityDatabaseFixture fixture)
    : IClassFixture<PostgreSqlIdentityDatabaseFixture>
{
    [Fact]
    public async Task Duplicate_email_is_expected_but_primary_key_failure_is_not()
    {
        var id = Guid.NewGuid();
        var email = $"postgres-identity-{id:N}@example.com";
        try
        {
            await using (var database = fixture.CreateContext())
            {
                IIdentityStore store = new PostgreSqlIdentityStore(database);
                Assert.True(await store.AddUserAsync(NewUser(id, email), CancellationToken.None));
            }

            await using (var database = fixture.CreateContext())
            {
                IIdentityStore store = new PostgreSqlIdentityStore(database);
                Assert.False(await store.AddUserAsync(NewUser(Guid.NewGuid(), email), CancellationToken.None));
            }

            await using (var database = fixture.CreateContext())
            {
                IIdentityStore store = new PostgreSqlIdentityStore(database);
                await Assert.ThrowsAsync<DbUpdateException>(() => store.AddUserAsync(
                    NewUser(id, $"other-{id:N}@example.com"), CancellationToken.None));
            }
        }
        finally
        {
            await fixture.DeleteUserAsync(id);
        }
    }

    [Fact]
    public async Task Reusing_a_refresh_token_revokes_its_replacement_and_family()
    {
        var user = NewUser(Guid.NewGuid(), $"postgres-refresh-{Guid.NewGuid():N}@example.com");
        var now = DateTimeOffset.UtcNow;
        var originalHash = $"original-{Guid.NewGuid():N}";
        var replacementHash = $"replacement-{Guid.NewGuid():N}";
        try
        {
            await fixture.InsertUserAsync(user);
            await using (var database = fixture.CreateContext())
            {
                IIdentityStore store = new PostgreSqlIdentityStore(database);
                await store.CreateRefreshFamilyAsync(user.Id, originalHash, now, now.AddDays(30),
                    now.AddDays(7), CancellationToken.None);
            }

            await using (var database = fixture.CreateContext())
            {
                IIdentityStore store = new PostgreSqlIdentityStore(database);
                var rotated = await store.RotateRefreshTokenAsync(originalHash, replacementHash,
                    now.AddMinutes(1), CancellationToken.None);
                Assert.Equal(user.Id, rotated.User?.Id);
                Assert.Equal(now.AddDays(7).AddMinutes(1), rotated.ExpiresAt);
                Assert.False(rotated.ReuseDetected);
            }

            await using (var database = fixture.CreateContext())
            {
                IIdentityStore store = new PostgreSqlIdentityStore(database);
                var replay = await store.RotateRefreshTokenAsync(originalHash, $"ignored-{Guid.NewGuid():N}",
                    now.AddMinutes(2), CancellationToken.None);
                Assert.True(replay.ReuseDetected);
                Assert.Null(replay.User);
            }

            await using (var database = fixture.CreateContext())
            {
                IIdentityStore store = new PostgreSqlIdentityStore(database);
                var afterReplay = await store.RotateRefreshTokenAsync(replacementHash,
                    $"ignored-{Guid.NewGuid():N}", now.AddMinutes(3), CancellationToken.None);
                Assert.Null(afterReplay.User);
                Assert.False(afterReplay.ReuseDetected);

                var family = await database.RefreshTokenFamilies.Include(value => value.Tokens)
                    .SingleAsync(value => value.UserId == user.Id);
                Assert.NotNull(family.RevokedAt);
                Assert.Equal(2, family.Tokens.Count);
                Assert.All(family.Tokens, token => Assert.NotNull(token.RevokedAt));
            }
        }
        finally
        {
            await fixture.DeleteUserAsync(user.Id);
        }
    }

    [Fact]
    public async Task Concurrent_refreshes_have_one_success_and_revoke_the_family_on_replay()
    {
        var user = NewUser(Guid.NewGuid(), $"postgres-race-{Guid.NewGuid():N}@example.com");
        var now = DateTimeOffset.UtcNow;
        var originalHash = $"original-{Guid.NewGuid():N}";
        var replacements = new[] { $"replacement-{Guid.NewGuid():N}", $"replacement-{Guid.NewGuid():N}" };
        try
        {
            await fixture.InsertUserAsync(user);
            await using (var database = fixture.CreateContext())
            {
                IIdentityStore store = new PostgreSqlIdentityStore(database);
                await store.CreateRefreshFamilyAsync(user.Id, originalHash, now, now.AddDays(30),
                    now.AddDays(7), CancellationToken.None);
            }

            async Task<RefreshRotationResult> RotateAsync(string replacement)
            {
                await using var database = fixture.CreateContext();
                IIdentityStore store = new PostgreSqlIdentityStore(database);
                return await store.RotateRefreshTokenAsync(originalHash, replacement, now.AddMinutes(1), CancellationToken.None);
            }

            var results = await Task.WhenAll(replacements.Select(RotateAsync));
            Assert.Single(results, result => result.User is not null);
            Assert.Single(results, result => result.ReuseDetected);

            await using (var database = fixture.CreateContext())
            {
                IIdentityStore store = new PostgreSqlIdentityStore(database);
                foreach (var replacement in replacements)
                {
                    var rejected = await store.RotateRefreshTokenAsync(replacement,
                        $"ignored-{Guid.NewGuid():N}", now.AddMinutes(2), CancellationToken.None);
                    Assert.Null(rejected.User);
                }
            }
        }
        finally
        {
            await fixture.DeleteUserAsync(user.Id);
        }
    }

    private static User NewUser(Guid id, string email) => new()
    {
        Id = id,
        Name = "PostgreSQL identity contract",
        Email = email,
        PasswordHash = "test-only-hash",
        Role = UserRole.Waiter,
        IsActive = true,
        CreatedAt = DateTimeOffset.UtcNow
    };
}

public sealed class PostgreSqlIdentityDatabaseFixture : IAsyncLifetime
{
    private const string TestConnectionString =
        "Host=127.0.0.1;Port=5433;Database=CardapioPostgreSqlTests;Username=postgres";

    public PostgreSqlDbContext CreateContext() => new(
        new DbContextOptionsBuilder<PostgreSqlDbContext>().UseNpgsql(TestConnectionString).Options);

    public async Task InitializeAsync()
    {
        await using var database = CreateContext();
        await database.Database.MigrateAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public async Task InsertUserAsync(User user)
    {
        await using var database = CreateContext();
        database.Users.Add(user);
        await database.SaveChangesAsync();
    }

    public async Task DeleteUserAsync(Guid userId)
    {
        await using var database = CreateContext();
        var user = await database.Users.Include(value => value.RefreshTokenFamilies)
            .ThenInclude(value => value.Tokens).SingleOrDefaultAsync(value => value.Id == userId);
        if (user is null) return;

        var tokens = user.RefreshTokenFamilies.SelectMany(value => value.Tokens).ToArray();
        foreach (var token in tokens) token.ReplacedByToken = null;
        database.RefreshTokens.RemoveRange(tokens);
        database.RefreshTokenFamilies.RemoveRange(user.RefreshTokenFamilies);
        database.Users.Remove(user);
        await database.SaveChangesAsync();
    }
}

[CollectionDefinition("PostgreSQL integration", DisableParallelization = true)]
public sealed class PostgreSqlIntegrationCollection { }
