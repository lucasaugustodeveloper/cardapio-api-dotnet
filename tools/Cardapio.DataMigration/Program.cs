using Cardapio.Infrastructure.Persistence;
using Cardapio.Infrastructure.PostgreSql.Persistence;
using Microsoft.EntityFrameworkCore;

if (args.Length is < 1 or > 2 || (args[0] != "verify" && args[0] != "copy") ||
    (args[0] == "copy" && (args.Length != 2 || args[1] != "--apply")) ||
    (args[0] == "verify" && args.Length != 1))
{
    Console.Error.WriteLine("Usage: verify | copy --apply");
    return 2;
}

try
{
    var sourceProvider = ReadProvider("CARDAPIO_MIGRATION_SOURCE_PROVIDER");
    var targetProvider = ReadProvider("CARDAPIO_MIGRATION_TARGET_PROVIDER");
    var sourceConnection = ReadRequired("CARDAPIO_MIGRATION_SOURCE_CONNECTION");
    var targetConnection = ReadRequired("CARDAPIO_MIGRATION_TARGET_CONNECTION");
    var expectedSourceDatabase = ReadRequired("CARDAPIO_MIGRATION_SOURCE_DATABASE");
    var expectedTargetDatabase = ReadRequired("CARDAPIO_MIGRATION_TARGET_DATABASE");

    await using var source = CreateContext(sourceProvider, sourceConnection);
    await using var target = CreateContext(targetProvider, targetConnection);
    MigrationOperationGuard.Validate(
        new MigrationEndpointIdentity(sourceProvider, source.Database.GetDbConnection().DataSource,
            source.Database.GetDbConnection().Database),
        new MigrationEndpointIdentity(targetProvider, target.Database.GetDbConnection().DataSource,
            target.Database.GetDbConnection().Database),
        expectedSourceDatabase, expectedTargetDatabase);

    if (args[0] == "copy")
    {
        await MigrationTransfer.CopyAsync(source, target);
    }

    var sourceInventory = await MigrationAudit.CaptureAsync(source);
    var targetInventory = await MigrationAudit.CaptureAsync(target);
    var differences = MigrationAudit.Compare(sourceInventory, targetInventory);
    if (differences.Count != 0)
    {
        foreach (var difference in differences)
        {
            Console.Error.WriteLine($"Mismatch: {difference.Table}.{difference.Field}");
        }
        return 1;
    }

    Console.WriteLine("Inventories match: 12 entity types and financial totals.");
    return 0;
}
catch (Exception error) when (error is MigrationCommandException or MigrationSafetyException)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}
catch (Exception)
{
    Console.Error.WriteLine("Migration operation failed. No connection details or row contents are printed.");
    return 2;
}

static string ReadRequired(string name) => Environment.GetEnvironmentVariable(name)
    ?? throw new MigrationCommandException($"Missing required environment variable: {name}.");

static PersistenceProvider ReadProvider(string name)
{
    var value = ReadRequired(name);
    return Enum.TryParse<PersistenceProvider>(value, ignoreCase: false, out var provider) &&
        Enum.IsDefined(provider)
        ? provider
        : throw new MigrationCommandException($"Invalid provider in {name}.");
}

static DbContext CreateContext(PersistenceProvider provider, string connection) => provider switch
{
    PersistenceProvider.SqlServer => new CardapioDbContext(
        new DbContextOptionsBuilder<CardapioDbContext>().UseSqlServer(connection).Options),
    PersistenceProvider.PostgreSql => new PostgreSqlDbContext(
        new DbContextOptionsBuilder<PostgreSqlDbContext>().UseNpgsql(connection).Options),
    _ => throw new MigrationCommandException("Unsupported provider.")
};

file sealed class MigrationCommandException(string message) : Exception(message);
