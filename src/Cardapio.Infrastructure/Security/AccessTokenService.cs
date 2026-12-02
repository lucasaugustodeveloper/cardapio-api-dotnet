using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cardapio.Application.Time;
using Cardapio.Application.Identity;
using Cardapio.Domain;

namespace Cardapio.Infrastructure.Security;

public sealed class AccessTokenService(string secret, IClock clock) : IAccessTokenService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly byte[] _key = Encoding.UTF8.GetBytes(secret);

    public const int LifetimeSeconds = 900;

    public string Create(User user)
    {
        var issuedAt = clock.UtcNow.ToUnixTimeSeconds();
        var header = Encode(JsonSerializer.SerializeToUtf8Bytes(new { alg = "HS256", typ = "JWT" }, JsonOptions));
        var payload = Encode(JsonSerializer.SerializeToUtf8Bytes(new
        {
            sub = user.Id,
            name = user.Name,
            email = user.Email,
            role = ToContractRole(user.Role),
            iat = issuedAt,
            exp = issuedAt + LifetimeSeconds,
            iss = "cardapio-api",
            aud = "cardapio-api"
        }, JsonOptions));
        var unsignedToken = $"{header}.{payload}";
        var signature = HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(unsignedToken));
        return $"{unsignedToken}.{Encode(signature)}";
    }

    public bool TryValidate(string token, out AccessTokenClaims claims)
    {
        claims = default!;
        if (token.Length > 8192)
        {
            return false;
        }
        var parts = token.Split('.');
        if (parts.Length != 3 || !TryDecode(parts[0], out var headerBytes)
            || !TryDecode(parts[1], out var payloadBytes) || !TryDecode(parts[2], out var signature))
        {
            return false;
        }

        try
        {
            using var header = JsonDocument.Parse(headerBytes);
            if (header.RootElement.GetProperty("alg").GetString() != "HS256")
            {
                return false;
            }

            var expected = HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"));
            if (!CryptographicOperations.FixedTimeEquals(signature, expected))
            {
                return false;
            }

            using var payload = JsonDocument.Parse(payloadBytes);
            var root = payload.RootElement;
            if (root.GetProperty("iss").GetString() != "cardapio-api"
                || root.GetProperty("aud").GetString() != "cardapio-api"
                || root.GetProperty("exp").GetInt64() <= clock.UtcNow.ToUnixTimeSeconds()
                || !Guid.TryParse(root.GetProperty("sub").GetString(), out var userId)
                || !TryParseRole(root.GetProperty("role").GetString(), out var role))
            {
                return false;
            }

            claims = new AccessTokenClaims(
                userId,
                root.GetProperty("name").GetString() ?? string.Empty,
                root.GetProperty("email").GetString() ?? string.Empty,
                role);
            return true;
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            return false;
        }
    }

    private static string Encode(byte[] value) => Convert.ToBase64String(value)
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool TryDecode(string value, out byte[] bytes)
    {
        bytes = [];
        try
        {
            var base64 = value.Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + ((4 - base64.Length % 4) % 4), '=');
            bytes = Convert.FromBase64String(base64);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string ToContractRole(UserRole role) => role switch
    {
        UserRole.Owner => "OWNER",
        UserRole.Manager => "MANAGER",
        UserRole.Waiter => "WAITER",
        UserRole.Kitchen => "KITCHEN",
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };

    private static bool TryParseRole(string? value, out UserRole role)
    {
        role = value switch
        {
            "OWNER" => UserRole.Owner,
            "MANAGER" => UserRole.Manager,
            "WAITER" => UserRole.Waiter,
            "KITCHEN" => UserRole.Kitchen,
            _ => (UserRole)(-1)
        };
        return Enum.IsDefined(role);
    }
}

