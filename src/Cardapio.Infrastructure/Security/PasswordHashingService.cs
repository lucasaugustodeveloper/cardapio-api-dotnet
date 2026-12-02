using Cardapio.Domain;
using Cardapio.Application.Identity;
using System.Globalization;
using System.Security.Cryptography;

namespace Cardapio.Infrastructure.Security;

public sealed class PasswordHashingService : IPasswordHashingService
{
    private const int Iterations = 210_000;
    private const int SaltSize = 16;
    private const int KeySize = 32;
    private readonly string _dummyHash = CreateHash("cardapio-invalid-user-dummy-password");

    public string Hash(User user, string password)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(password);
        return CreateHash(password);
    }

    public bool VerifyUnknownUser(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        return VerifyHash(_dummyHash, password);
    }

    private static string CreateHash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var derivedKey = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, KeySize);
        try
        {
            return FormattableString.Invariant(
                $"pbkdf2-sha256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(derivedKey)}");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(derivedKey);
            CryptographicOperations.ZeroMemory(salt);
        }
    }

    public bool Verify(User user, string password)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(password);
        return VerifyHash(user.PasswordHash, password);
    }

    private static bool VerifyHash(string encodedHash, string password)
    {
        var fields = encodedHash.Split('$');
        if (fields.Length != 4 || fields[0] != "pbkdf2-sha256"
            || !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var iterations)
            || iterations is < 100_000 or > 2_000_000)
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(fields[2]);
            var expected = Convert.FromBase64String(fields[3]);
            if (salt.Length != SaltSize || expected.Length != KeySize)
            {
                return false;
            }

            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, KeySize);
            try
            {
                return CryptographicOperations.FixedTimeEquals(actual, expected);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(actual);
                CryptographicOperations.ZeroMemory(expected);
                CryptographicOperations.ZeroMemory(salt);
            }
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
