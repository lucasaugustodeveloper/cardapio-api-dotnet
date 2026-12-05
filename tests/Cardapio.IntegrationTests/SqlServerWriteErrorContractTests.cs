using Cardapio.Domain;
using Cardapio.Application.Identity;
using Cardapio.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Cardapio.IntegrationTests;

[Collection("API boundary")]
public sealed class SqlServerWriteErrorContractTests(ApiTestWebApplicationFactory factory)
    : IClassFixture<ApiTestWebApplicationFactory>
{
    [Fact]
    public async Task Identity_store_treats_duplicate_email_as_expected_but_preserves_primary_key_failure()
    {
        var id = Guid.NewGuid();
        var email = $"sql-error-{id:N}@example.com";
        try
        {
            using (var scope = factory.Services.CreateScope())
            {
                var store = scope.ServiceProvider.GetRequiredService<IIdentityStore>();
                Assert.True(await store.AddUserAsync(NewUser(id, email), CancellationToken.None));
            }

            using (var scope = factory.Services.CreateScope())
            {
                var store = scope.ServiceProvider.GetRequiredService<IIdentityStore>();
                Assert.False(await store.AddUserAsync(NewUser(Guid.NewGuid(), email), CancellationToken.None));
            }

            using (var scope = factory.Services.CreateScope())
            {
                var store = scope.ServiceProvider.GetRequiredService<IIdentityStore>();
                await Assert.ThrowsAsync<DbUpdateException>(() =>
                    store.AddUserAsync(NewUser(id, $"other-{id:N}@example.com"), CancellationToken.None));
            }
        }
        finally
        {
            using var scope = factory.Services.CreateScope();
            var database = scope.ServiceProvider.GetRequiredService<CardapioDbContext>();
            var rows = await database.Users.Where(user => user.Id == id || user.Email == email
                || user.Email == $"other-{id:N}@example.com").ToArrayAsync();
            if (rows.Length != 0)
            {
                database.Users.RemoveRange(rows);
                await database.SaveChangesAsync();
            }
        }
    }

    private static User NewUser(Guid id, string email) => new()
    {
        Id = id,
        Name = "SQL error contract",
        Email = email,
        PasswordHash = "test-only-hash",
        Role = UserRole.Waiter,
        IsActive = true,
        CreatedAt = DateTimeOffset.UtcNow
    };
}
