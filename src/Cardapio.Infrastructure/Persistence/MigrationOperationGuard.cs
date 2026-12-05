namespace Cardapio.Infrastructure.Persistence;

public sealed record MigrationEndpointIdentity(PersistenceProvider Provider, string DataSource, string Database);

public sealed class MigrationSafetyException(string message) : Exception(message);

public static class MigrationOperationGuard
{
    public static void Validate(MigrationEndpointIdentity source, MigrationEndpointIdentity target,
        string expectedSourceDatabase, string expectedTargetDatabase)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        if (string.IsNullOrWhiteSpace(expectedSourceDatabase) ||
            string.IsNullOrWhiteSpace(expectedTargetDatabase) ||
            !string.Equals(source.Database, expectedSourceDatabase, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(target.Database, expectedTargetDatabase, StringComparison.OrdinalIgnoreCase))
        {
            throw new MigrationSafetyException("A connection points to an unexpected database.");
        }

        if (source.Provider == target.Provider &&
            string.Equals(source.DataSource, target.DataSource, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(source.Database, target.Database, StringComparison.OrdinalIgnoreCase))
        {
            throw new MigrationSafetyException("Source and target must be different databases.");
        }
    }
}
