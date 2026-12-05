using Cardapio.Api.Configuration;
using Cardapio.Application.Identity;
using Cardapio.Application.Menu;
using Cardapio.Application.Orders;
using Cardapio.Application.Tables;
using Cardapio.Infrastructure.Menu;
using Cardapio.Infrastructure.Orders;
using Cardapio.Infrastructure.Persistence;
using Cardapio.Infrastructure.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class PersistenceProviderSelectionTests
{
    private const string ConnectionString = "Server=localhost;Database=ModelOnly;User ID=unused;Password=never-echo-this;TrustServerCertificate=True";

    [Fact]
    public void Load_defaults_to_sql_server_when_provider_is_missing()
    {
        var settings = Load(null);

        Assert.Equal(PersistenceProvider.SqlServer, settings.PersistenceProvider);
    }

    [Theory]
    [InlineData("SqlServer")]
    [InlineData("sqlserver")]
    public void Load_accepts_explicit_sql_server_provider(string provider)
    {
        var settings = Load(provider);

        Assert.Equal(PersistenceProvider.SqlServer, settings.PersistenceProvider);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Postgres")]
    [InlineData("SqlServer,Postgres")]
    public void Load_rejects_unknown_provider_without_exposing_configuration(string provider)
    {
        var error = Assert.Throws<ApiConfigurationException>(() => Load(provider));

        Assert.Contains("Persistence:Provider", error.Message);
        if (provider.Length > 0)
        {
            Assert.DoesNotContain(provider, error.Message, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("never-echo-this", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Sql_server_selection_registers_context_and_all_matching_repositories()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCardapioPersistence(PersistenceProvider.SqlServer, ConnectionString);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var scoped = scope.ServiceProvider;

        var context = scoped.GetRequiredService<CardapioDbContext>();
        Assert.True(context.Database.IsSqlServer());
        Assert.IsType<IdentityStore>(scoped.GetRequiredService<IIdentityStore>());
        Assert.IsType<MenuRepository>(scoped.GetRequiredService<IMenuRepository>());
        Assert.IsType<OrderRepository>(scoped.GetRequiredService<IOrderRepository>());
        Assert.IsType<TableRepository>(scoped.GetRequiredService<ITableRepository>());
        Assert.Contains("20261202200632_InitialDomainModel", context.Database.GetMigrations());
    }

    [Fact]
    public void Unknown_selection_fails_before_registering_any_provider_services()
    {
        var services = new ServiceCollection();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            services.AddCardapioPersistence((PersistenceProvider)999, ConnectionString));
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(CardapioDbContext));
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(IIdentityStore));
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(IMenuRepository));
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(IOrderRepository));
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(ITableRepository));
    }

    private static ApiRuntimeSettings Load(string? provider)
    {
        var entries = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = ConnectionString,
            ["JWT_SECRET"] = "0123456789abcdef0123456789abcdef"
        };
        if (provider is not null)
        {
            entries["Persistence:Provider"] = provider;
        }

        return ApiRuntimeSettings.Load(new ConfigurationBuilder().AddInMemoryCollection(entries).Build(), "Development");
    }
}
