using Cardapio.Api.Configuration;
using Cardapio.Application.Identity;
using Cardapio.Application.Menu;
using Cardapio.Application.Orders;
using Cardapio.Application.Tables;
using Cardapio.Infrastructure.Persistence;
using Cardapio.Infrastructure.PostgreSql.Menu;
using Cardapio.Infrastructure.PostgreSql.Orders;
using Cardapio.Infrastructure.PostgreSql.Persistence;
using Cardapio.Infrastructure.PostgreSql.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class PostgreSqlProviderSelectionTests
{
    private const string ConnectionString = "Host=localhost;Database=ModelOnly;Username=unused;Password=never-echo-this";

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("postgresql")]
    public void Load_accepts_postgresql_with_host_connection_string(string providerName)
    {
        var settings = Load(providerName, ConnectionString);

        Assert.Equal(PersistenceProvider.PostgreSql, settings.PersistenceProvider);
    }

    [Fact]
    public void Load_rejects_wrong_connection_string_without_exposing_it()
    {
        var error = Assert.Throws<ApiConfigurationException>(() =>
            Load("PostgreSql", "Server=localhost;Database=ModelOnly;Password=never-echo-this"));

        Assert.Contains("ConnectionStrings:Default", error.Message);
        Assert.DoesNotContain("never-echo-this", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void PostgreSql_selection_registers_only_its_context_and_all_four_repositories()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCardapioPersistence(PersistenceProvider.PostgreSql, ConnectionString);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var scoped = scope.ServiceProvider;

        var context = scoped.GetRequiredService<PostgreSqlDbContext>();
        Assert.True(context.Database.IsNpgsql());
        Assert.IsType<PostgreSqlIdentityStore>(scoped.GetRequiredService<IIdentityStore>());
        Assert.IsType<PostgreSqlMenuRepository>(scoped.GetRequiredService<IMenuRepository>());
        Assert.IsType<PostgreSqlOrderRepository>(scoped.GetRequiredService<IOrderRepository>());
        Assert.IsType<PostgreSqlTableRepository>(scoped.GetRequiredService<ITableRepository>());
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(CardapioDbContext));
        Assert.Contains("InitialPostgreSqlModel", context.Database.GetMigrations().Single(), StringComparison.Ordinal);
    }

    private static ApiRuntimeSettings Load(string provider, string connectionString) =>
        ApiRuntimeSettings.Load(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Persistence:Provider"] = provider,
            ["ConnectionStrings:Default"] = connectionString,
            ["JWT_SECRET"] = "0123456789abcdef0123456789abcdef"
        }).Build(), "Development");
}
