using Cardapio.Domain;
using Cardapio.Infrastructure.Security;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class PasswordHashingServiceTests
{
    private readonly PasswordHashingService _service = new();

    [Fact]
    public void Hash_uses_a_unique_salt_and_verifies_only_the_original_password()
    {
        var firstUser = new User();
        var secondUser = new User();

        firstUser.PasswordHash = _service.Hash(firstUser, "correct-horse-battery");
        secondUser.PasswordHash = _service.Hash(secondUser, "correct-horse-battery");

        Assert.NotEqual(firstUser.PasswordHash, secondUser.PasswordHash);
        Assert.DoesNotContain("correct-horse-battery", firstUser.PasswordHash, StringComparison.Ordinal);
        Assert.True(_service.Verify(firstUser, "correct-horse-battery"));
        Assert.False(_service.Verify(firstUser, "incorrect-horse-battery"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("pbkdf2-sha256$1$bad$bad")]
    [InlineData("other$210000$YWJj$YWJj")]
    public void Verify_rejects_empty_or_malformed_hashes(string hash)
    {
        var user = new User { PasswordHash = hash };

        Assert.False(_service.Verify(user, "any-password"));
    }

    [Fact]
    public void VerifyUnknownUser_verifies_against_dummy_hash_without_matching_typical_passwords()
    {
        Assert.False(_service.VerifyUnknownUser("another-password"));
    }
}
