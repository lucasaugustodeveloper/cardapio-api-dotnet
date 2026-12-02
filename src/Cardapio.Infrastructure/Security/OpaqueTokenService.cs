using System.Security.Cryptography;
using System.Text;
using Cardapio.Application.Security;

namespace Cardapio.Infrastructure.Security;

public sealed class OpaqueTokenService : IOpaqueTokenService
{
    private const int TokenEntropyBytes = 32;
    private const int Sha256Bytes = 32;

    public string Generate()
    {
        var tokenBytes = RandomNumberGenerator.GetBytes(TokenEntropyBytes);
        return Convert.ToBase64String(tokenBytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public string Hash(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    public bool Matches(string token, string? storedHash)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (string.IsNullOrEmpty(storedHash))
        {
            return false;
        }

        byte[] expectedHash;
        try
        {
            expectedHash = Convert.FromHexString(storedHash);
        }
        catch (FormatException)
        {
            return false;
        }

        if (expectedHash.Length != Sha256Bytes)
        {
            CryptographicOperations.ZeroMemory(expectedHash);
            return false;
        }

        var actualHash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        try
        {
            return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(actualHash);
            CryptographicOperations.ZeroMemory(expectedHash);
        }
    }
}
