using Cardapio.Application.Security;
using Cardapio.Infrastructure.Security;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class OpaqueTokenServiceTests
{
    [Fact]
    public void Generate_returns_url_safe_token_with_256_bits_of_randomness()
    {
        IOpaqueTokenService service = new OpaqueTokenService();

        var token = service.Generate();

        Assert.Equal(43, token.Length);
        Assert.All(token, character => Assert.True(char.IsAsciiLetterOrDigit(character) || character is '-' or '_'));
        Assert.DoesNotContain("=", token, StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_returns_distinct_tokens_across_repeated_calls()
    {
        var service = new OpaqueTokenService();

        var tokens = Enumerable.Range(0, 256).Select(_ => service.Generate()).ToArray();

        Assert.Equal(tokens.Length, tokens.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Hash_returns_sha256_hex_and_matches_only_the_original_token()
    {
        IOpaqueTokenService service = new OpaqueTokenService();
        const string token = "abc";

        var hash = service.Hash(token);

        Assert.Equal("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", hash);
        Assert.True(service.Matches(token, hash));
        Assert.True(service.Matches(token, hash.ToLowerInvariant()));
        Assert.False(service.Matches("abd", hash));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-sha256-hash")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000")]
    public void Matches_rejects_missing_malformed_or_non_matching_hashes(string? storedHash)
    {
        var service = new OpaqueTokenService();

        Assert.False(service.Matches("candidate", storedHash));
    }

    [Fact]
    public void Hash_rejects_null_token()
    {
        var service = new OpaqueTokenService();

        Assert.Throws<ArgumentNullException>(() => service.Hash(null!));
    }
}
