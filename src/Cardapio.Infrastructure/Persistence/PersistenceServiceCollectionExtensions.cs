using Cardapio.Application.Identity;
using Cardapio.Application.Menu;
using Cardapio.Application.Orders;
using Cardapio.Application.Tables;
using Cardapio.Infrastructure.Menu;
using Cardapio.Infrastructure.Orders;
using Cardapio.Infrastructure.PostgreSql.Menu;
using Cardapio.Infrastructure.PostgreSql.Orders;
using Cardapio.Infrastructure.PostgreSql.Persistence;
using Cardapio.Infrastructure.PostgreSql.Tables;
using Cardapio.Infrastructure.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cardapio.Infrastructure.Persistence;

public static class PersistenceServiceCollectionExtensions
{
    public static IServiceCollection AddCardapioPersistence(
        this IServiceCollection services,
        string connectionString)
        => services.AddCardapioPersistence(PersistenceProvider.SqlServer, connectionString);

    public static IServiceCollection AddCardapioPersistence(
        this IServiceCollection services,
        PersistenceProvider provider,
        string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        if (provider is not (PersistenceProvider.SqlServer or PersistenceProvider.PostgreSql))
        {
            throw new ArgumentOutOfRangeException(nameof(provider));
        }

        if (provider == PersistenceProvider.SqlServer)
        {
            services.AddDbContext<CardapioDbContext>(options => options.UseSqlServer(
                connectionString,
                sqlServer => sqlServer.MigrationsAssembly(typeof(CardapioDbContext).Assembly.GetName().Name)));
            services.AddScoped<IIdentityStore, IdentityStore>();
            services.AddScoped<IMenuRepository, MenuRepository>();
            services.AddScoped<IOrderRepository, OrderRepository>();
            services.AddScoped<ITableRepository, TableRepository>();
        }
        else
        {
            services.AddDbContext<PostgreSqlDbContext>(options => options.UseNpgsql(
                connectionString,
                postgres => postgres.MigrationsAssembly(typeof(PostgreSqlDbContext).Assembly.GetName().Name)));
            services.AddScoped<IIdentityStore, PostgreSqlIdentityStore>();
            services.AddScoped<IMenuRepository, PostgreSqlMenuRepository>();
            services.AddScoped<IOrderRepository, PostgreSqlOrderRepository>();
            services.AddScoped<ITableRepository, PostgreSqlTableRepository>();
        }
        return services;
    }
}
