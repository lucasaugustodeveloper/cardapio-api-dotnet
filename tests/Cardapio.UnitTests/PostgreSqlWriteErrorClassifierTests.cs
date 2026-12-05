using Cardapio.Infrastructure.PostgreSql.Persistence;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class PostgreSqlWriteErrorClassifierTests
{
    [Fact]
    public void Unique_violation_matches_only_the_named_constraint()
    {
        Assert.True(PostgreSqlWriteErrorClassifier.IsUniqueViolation("23505", "IX_Users_Email", "IX_Users_Email"));
        Assert.False(PostgreSqlWriteErrorClassifier.IsUniqueViolation("23505", "PK_Users", "IX_Users_Email"));
        Assert.False(PostgreSqlWriteErrorClassifier.IsUniqueViolation("23505", "IX_Users_Email_Extra", "IX_Users_Email"));
        Assert.False(PostgreSqlWriteErrorClassifier.IsUniqueViolation("23505", null, "IX_Users_Email"));
    }

    [Fact]
    public void Foreign_key_violation_matches_only_the_named_constraint()
    {
        Assert.True(PostgreSqlWriteErrorClassifier.IsForeignKeyViolation("23503",
            "FK_Products_Categories_CategoryId", "FK_Products_Categories_CategoryId"));
        Assert.False(PostgreSqlWriteErrorClassifier.IsForeignKeyViolation("23503",
            "FK_Orders_Products_ProductId", "FK_Products_Categories_CategoryId"));
        Assert.False(PostgreSqlWriteErrorClassifier.IsForeignKeyViolation("23505",
            "FK_Products_Categories_CategoryId", "FK_Products_Categories_CategoryId"));
    }

    [Theory]
    [InlineData("40001")]
    [InlineData("40P01")]
    [InlineData("23503")]
    public void Other_database_errors_are_not_email_conflicts(string sqlState)
    {
        Assert.False(PostgreSqlWriteErrorClassifier.IsUniqueViolation(sqlState,
            "IX_Users_Email", "IX_Users_Email"));
    }
}
