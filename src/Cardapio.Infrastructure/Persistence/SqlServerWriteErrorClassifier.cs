using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Cardapio.Infrastructure.Persistence;

public static class SqlServerWriteErrorClassifier
{
    public static bool IsUniqueViolation(DbUpdateException exception, string constraintName) =>
        exception.InnerException is SqlException sql
        && IsUniqueViolation(sql.Number, sql.Message, constraintName);

    public static bool IsForeignKeyViolation(DbUpdateException exception, string constraintName) =>
        exception.InnerException is SqlException sql
        && IsForeignKeyViolation(sql.Number, sql.Message, constraintName);

    public static bool IsUniqueViolation(int errorNumber, string message, string constraintName) =>
        errorNumber is 2601 or 2627 && NamesConstraint(message, constraintName);

    public static bool IsForeignKeyViolation(int errorNumber, string message, string constraintName) =>
        errorNumber == 547 && NamesConstraint(message, constraintName);

    private static bool NamesConstraint(string message, string constraintName) =>
        !string.IsNullOrWhiteSpace(constraintName)
        && message.Contains($"'{constraintName}'", StringComparison.Ordinal);
}
