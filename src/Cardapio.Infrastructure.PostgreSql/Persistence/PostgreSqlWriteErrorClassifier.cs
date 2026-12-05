using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Cardapio.Infrastructure.PostgreSql.Persistence;

public static class PostgreSqlWriteErrorClassifier
{
    public static bool IsUniqueViolation(DbUpdateException exception, string constraintName) =>
        exception.InnerException is PostgresException postgres
        && IsUniqueViolation(postgres.SqlState, postgres.ConstraintName, constraintName);

    public static bool IsForeignKeyViolation(DbUpdateException exception, string constraintName) =>
        exception.InnerException is PostgresException postgres
        && IsForeignKeyViolation(postgres.SqlState, postgres.ConstraintName, constraintName);

    public static bool IsUniqueViolation(string sqlState, string? actualConstraintName, string expectedConstraintName) =>
        sqlState == PostgresErrorCodes.UniqueViolation && NamesConstraint(actualConstraintName, expectedConstraintName);

    public static bool IsForeignKeyViolation(string sqlState, string? actualConstraintName, string expectedConstraintName) =>
        sqlState == PostgresErrorCodes.ForeignKeyViolation && NamesConstraint(actualConstraintName, expectedConstraintName);

    private static bool NamesConstraint(string? actualConstraintName, string expectedConstraintName) =>
        !string.IsNullOrWhiteSpace(expectedConstraintName)
        && string.Equals(actualConstraintName, expectedConstraintName, StringComparison.Ordinal);
}
