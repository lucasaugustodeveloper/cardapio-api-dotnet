using Cardapio.Domain;

namespace Cardapio.Application.Identity;

public interface IPasswordHashingService
{
    string Hash(User user, string password);
    bool Verify(User user, string password);
    bool VerifyUnknownUser(string password);
}

public interface IAccessTokenService
{
    string Create(User user);
    bool TryValidate(string token, out AccessTokenClaims claims);
}

public sealed record AccessTokenClaims(Guid UserId, string Name, string Email, UserRole Role);

public interface IIdentityStore
{
    Task<User?> FindByEmailAsync(string email, CancellationToken cancellationToken);
    Task<User?> FindActiveUserAsync(Guid userId, CancellationToken cancellationToken);
    Task CreateRefreshFamilyAsync(
        Guid userId,
        string tokenHash,
        DateTimeOffset now,
        DateTimeOffset absoluteExpiresAt,
        DateTimeOffset tokenExpiresAt,
        CancellationToken cancellationToken);
    Task<RefreshRotationResult> RotateRefreshTokenAsync(
        string currentTokenHash,
        string replacementTokenHash,
        DateTimeOffset now,
        CancellationToken cancellationToken);
    Task RevokeRefreshFamilyAsync(string tokenHash, DateTimeOffset now, CancellationToken cancellationToken);
    Task<IReadOnlyList<User>> ListTeamMembersAsync(CancellationToken cancellationToken);
    Task<bool> AddUserAsync(User user, CancellationToken cancellationToken);
}

public sealed record RefreshRotationResult(User? User, DateTimeOffset? ExpiresAt, bool ReuseDetected);

public sealed record AuthenticationSession(
    string AccessToken,
    string RefreshToken,
    string Role,
    DateTimeOffset RefreshExpiresAt);
