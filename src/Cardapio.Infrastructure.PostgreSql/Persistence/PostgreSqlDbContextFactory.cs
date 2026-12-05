using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Cardapio.Infrastructure.PostgreSql.Persistence;

public sealed class PostgreSqlDbContextFactory : IDesignTimeDbContextFactory<PostgreSqlDbContext>
{
    public PostgreSqlDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Default")
            ?? "Host=localhost;Database=CardapioPostgreSqlDesignOnly;Username=unused;Password=unused";
        var options = new DbContextOptionsBuilder<PostgreSqlDbContext>()
            .UseNpgsql(connectionString, postgres => postgres.MigrationsAssembly(typeof(PostgreSqlDbContext).Assembly.GetName().Name))
            .Options;
        return new PostgreSqlDbContext(options);
    }
}
