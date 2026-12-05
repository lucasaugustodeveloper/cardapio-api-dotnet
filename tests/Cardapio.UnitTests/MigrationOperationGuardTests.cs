using Cardapio.Infrastructure.Persistence;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class MigrationOperationGuardTests
{
    [Fact]
    public void Validate_accepts_expected_distinct_database_endpoints()
    {
        var source = new MigrationEndpointIdentity(PersistenceProvider.SqlServer, "server", "Source");
        var target = new MigrationEndpointIdentity(PersistenceProvider.PostgreSql, "server", "Target");

        MigrationOperationGuard.Validate(source, target, "Source", "Target");
    }

    [Fact]
    public void Validate_rejects_unexpected_target_database()
    {
        var source = new MigrationEndpointIdentity(PersistenceProvider.SqlServer, "server", "Source");
        var target = new MigrationEndpointIdentity(PersistenceProvider.PostgreSql, "server", "Wrong");

        Assert.Throws<MigrationSafetyException>(() =>
            MigrationOperationGuard.Validate(source, target, "Source", "Target"));
    }

    [Fact]
    public void Validate_rejects_same_database_for_both_sides()
    {
        var endpoint = new MigrationEndpointIdentity(PersistenceProvider.SqlServer, "server", "Source");

        Assert.Throws<MigrationSafetyException>(() =>
            MigrationOperationGuard.Validate(endpoint, endpoint, "Source", "Source"));
    }
}
