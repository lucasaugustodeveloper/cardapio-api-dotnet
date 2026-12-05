using Cardapio.Infrastructure.Persistence;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class SqlServerWriteErrorClassifierTests
{
    [Theory]
    [InlineData(2601)]
    [InlineData(2627)]
    public void Unique_violation_matches_only_the_named_constraint(int errorNumber)
    {
        const string message = "Cannot insert duplicate key row with unique index 'IX_Users_Email'.";

        Assert.True(SqlServerWriteErrorClassifier.IsUniqueViolation(errorNumber, message, "IX_Users_Email"));
        Assert.False(SqlServerWriteErrorClassifier.IsUniqueViolation(errorNumber, message, "PK_Users"));
        Assert.False(SqlServerWriteErrorClassifier.IsUniqueViolation(errorNumber, message, "IX_Users_Email_Extra"));
    }

    [Theory]
    [InlineData(547)]
    [InlineData(1205)]
    [InlineData(0)]
    public void Other_sql_errors_are_not_unique_violations(int errorNumber)
    {
        Assert.False(SqlServerWriteErrorClassifier.IsUniqueViolation(errorNumber,
            "The duplicate key is in 'IX_Users_Email'.", "IX_Users_Email"));
    }

    [Fact]
    public void Foreign_key_violation_matches_only_the_named_constraint()
    {
        const string message = "The DELETE statement conflicted with the REFERENCE constraint 'FK_Products_Categories_CategoryId'.";

        Assert.True(SqlServerWriteErrorClassifier.IsForeignKeyViolation(547, message,
            "FK_Products_Categories_CategoryId"));
        Assert.False(SqlServerWriteErrorClassifier.IsForeignKeyViolation(547, message,
            "FK_Products_Categories_CategoryId_Extra"));
        Assert.False(SqlServerWriteErrorClassifier.IsForeignKeyViolation(2601, message,
            "FK_Products_Categories_CategoryId"));
    }
}
