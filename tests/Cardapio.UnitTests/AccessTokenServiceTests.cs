using System.Text;
using System.Text.Json;
using Cardapio.Application.Time;
using Cardapio.Domain;
using Cardapio.Infrastructure.Security;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class AccessTokenServiceTests
{
    private static readonly DateTimeOffset IssuedAt = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private const string Secret = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void Create_emits_HS256_token_with_contract_claims_and_15_minute_expiry()
    {
        var service = new AccessTokenService(Secret, new FixedClock(IssuedAt));
        var user = new User
        {
            Id = Guid.NewGuid(),
            Name = "Manager",
            Email = "manager@example.com",
            Role = UserRole.Manager
        };

        var token = service.Create(user);
        var segments = token.Split('.');
        var header = JsonDocument.Parse(Decode(segments[0]));
        var payload = JsonDocument.Parse(Decode(segments[1]));

        Assert.Equal("HS256", header.RootElement.GetProperty("alg").GetString());
        Assert.Equal(user.Id.ToString(), payload.RootElement.GetProperty("sub").GetString());
        Assert.Equal(user.Name, payload.RootElement.GetProperty("name").GetString());
        Assert.Equal(user.Email, payload.RootElement.GetProperty("email").GetString());
        Assert.Equal("MANAGER", payload.RootElement.GetProperty("role").GetString());
        Assert.Equal("cardapio-api", payload.RootElement.GetProperty("iss").GetString());
        Assert.Equal("cardapio-api", payload.RootElement.GetProperty("aud").GetString());
        Assert.Equal(IssuedAt.ToUnixTimeSeconds(), payload.RootElement.GetProperty("iat").GetInt64());
        Assert.Equal(IssuedAt.ToUnixTimeSeconds() + 900, payload.RootElement.GetProperty("exp").GetInt64());
        Assert.True(service.TryValidate(token, out var claims));
        Assert.Equal(user.Id, claims.UserId);
        Assert.Equal(UserRole.Manager, claims.Role);
    }

    [Theory]
    [InlineData(UserRole.Owner, "OWNER")]
    [InlineData(UserRole.Manager, "MANAGER")]
    [InlineData(UserRole.Waiter, "WAITER")]
    [InlineData(UserRole.Kitchen, "KITCHEN")]
    public void Create_preserves_each_supported_role(UserRole role, string contractRole)
    {
        var service = new AccessTokenService(Secret, new FixedClock(IssuedAt));
        var token = service.Create(new User { Name = "Team", Email = "team@example.com", Role = role });
        var payload = JsonDocument.Parse(Decode(token.Split('.')[1]));

        Assert.Equal(contractRole, payload.RootElement.GetProperty("role").GetString());
    }

    [Fact]
    public void TryValidate_rejects_tampered_and_expired_tokens()
    {
        var service = new AccessTokenService(Secret, new FixedClock(IssuedAt));
        var token = service.Create(new User { Name = "Waiter", Email = "w@example.com", Role = UserRole.Waiter });
        var signatureStart = token.LastIndexOf('.') + 1;
        var replacement = token[signatureStart] == 'a' ? 'b' : 'a';
        var tampered = token[..signatureStart] + replacement + token[(signatureStart + 1)..];
        var expiredService = new AccessTokenService(Secret, new FixedClock(IssuedAt.AddMinutes(15)));

        Assert.False(service.TryValidate(tampered, out _));
        Assert.False(expiredService.TryValidate(token, out _));
    }

    private static byte[] Decode(string value)
    {
        var base64 = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(base64.PadRight(base64.Length + ((4 - base64.Length % 4) % 4), '='));
    }

    private sealed class FixedClock(DateTimeOffset value) : IClock
    {
        public DateTimeOffset UtcNow => value;
    }
}
