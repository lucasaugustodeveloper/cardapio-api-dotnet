using Cardapio.Domain;
using Cardapio.Infrastructure.Persistence;
using Cardapio.Infrastructure.PostgreSql.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Cardapio.IntegrationTests;

[Collection("PostgreSQL integration")]
public sealed class MigrationAuditContractTests(PostgreSqlIdentityDatabaseFixture fixture)
    : IClassFixture<PostgreSqlIdentityDatabaseFixture>
{
    [Theory]
    [InlineData(PersistenceProvider.SqlServer)]
    [InlineData(PersistenceProvider.PostgreSql)]
    public async Task Capture_detects_added_row_for_each_provider(PersistenceProvider provider)
    {
        Assert.NotNull(fixture);
        using var factory = new ProviderContractWebApplicationFactory(provider);
        using var scope = factory.Services.CreateScope();
        var database = provider == PersistenceProvider.SqlServer
            ? (DbContext)scope.ServiceProvider.GetRequiredService<CardapioDbContext>()
            : scope.ServiceProvider.GetRequiredService<PostgreSqlDbContext>();
        var before = await MigrationAudit.CaptureAsync(database);
        var category = new Category
        {
            Name = $"Migration audit {Guid.NewGuid():N}",
            CreatedAt = DateTimeOffset.UtcNow
        };

        try
        {
            database.Set<Category>().Add(category);
            await database.SaveChangesAsync();

            var after = await MigrationAudit.CaptureAsync(database);
            Assert.Contains(MigrationAudit.Compare(before, after),
                value => value.Table == nameof(Category) && value.Field == "Count");
            Assert.Equal(before.Tables.Single(value => value.Name == nameof(Category)).Count + 1,
                after.Tables.Single(value => value.Name == nameof(Category)).Count);
            Assert.Equal(12, after.Tables.Count);

            category.Name = $"Changed audit {Guid.NewGuid():N}";
            await database.SaveChangesAsync();
            var changed = await MigrationAudit.CaptureAsync(database);
            Assert.Equal(after.Tables.Single(value => value.Name == nameof(Category)).Count,
                changed.Tables.Single(value => value.Name == nameof(Category)).Count);
            Assert.Contains(MigrationAudit.Compare(after, changed),
                value => value.Table == nameof(Category) && value.Field == "Sha256");
        }
        finally
        {
            await database.Set<Category>().Where(value => value.Id == category.Id).ExecuteDeleteAsync();
        }
    }
}
