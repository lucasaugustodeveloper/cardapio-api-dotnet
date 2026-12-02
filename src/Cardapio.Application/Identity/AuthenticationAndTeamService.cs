using Cardapio.Application.Security;
using Cardapio.Application.Time;
using Cardapio.Domain;

namespace Cardapio.Application.Identity;

public sealed class AuthenticationAndTeamService(
    IIdentityStore identityStore,
    IPasswordHashingService passwords,
    IAccessTokenService accessTokens,
    IOpaqueTokenService opaqueTokens,
    IClock clock)
{
    private static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(7);
    private static readonly TimeSpan RefreshAbsoluteLifetime = TimeSpan.FromDays(30);

    public async Task<AuthenticationSession?> LoginAsync(
        string email,
        string password,
        CancellationToken cancellationToken)
    {
        var user = await identityStore.FindByEmailAsync(NormalizeEmail(email), cancellationToken);
        var passwordMatches = user is null
            ? passwords.VerifyUnknownUser(password)
            : passwords.Verify(user, password);
        if (user is null || !user.IsActive || !passwordMatches)
        {
            return null;
        }

        var now = clock.UtcNow;
        var refreshToken = opaqueTokens.Generate();
        var expiresAt = now.Add(RefreshLifetime);
        await identityStore.CreateRefreshFamilyAsync(
            user.Id,
            opaqueTokens.Hash(refreshToken),
            now,
            now.Add(RefreshAbsoluteLifetime),
            expiresAt,
            cancellationToken);
        return CreateSession(user, refreshToken, expiresAt);
    }

    public async Task<AuthenticationSession?> RefreshAsync(string? refreshToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return null;
        }

        var replacement = opaqueTokens.Generate();
        var result = await identityStore.RotateRefreshTokenAsync(
            opaqueTokens.Hash(refreshToken), opaqueTokens.Hash(replacement), clock.UtcNow, cancellationToken);
        return result.User is null || result.ExpiresAt is null
            ? null
            : CreateSession(result.User, replacement, result.ExpiresAt.Value);
    }

    public async Task LogoutAsync(string? refreshToken, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(refreshToken))
        {
            await identityStore.RevokeRefreshFamilyAsync(
                opaqueTokens.Hash(refreshToken), clock.UtcNow, cancellationToken);
        }
    }

    public Task<IReadOnlyList<User>> ListTeamMembersAsync(CancellationToken cancellationToken) =>
        identityStore.ListTeamMembersAsync(cancellationToken);

    public async Task<User?> CreateTeamMemberAsync(
        string name,
        string email,
        string password,
        UserRole role,
        CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(role) || role == UserRole.Owner)
        {
            throw new ArgumentException("OWNER cannot be created through the team API.", nameof(role));
        }

        var user = new User
        {
            Name = name.Trim(),
            Email = NormalizeEmail(email),
            Role = role,
            IsActive = true,
            CreatedAt = clock.UtcNow
        };
        user.PasswordHash = passwords.Hash(user, password);
        return await identityStore.AddUserAsync(user, cancellationToken) ? user : null;
    }

    private AuthenticationSession CreateSession(User user, string refreshToken, DateTimeOffset expiresAt) =>
        new(accessTokens.Create(user), refreshToken, RoleName(user.Role), expiresAt);

    private static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    private static string RoleName(UserRole role) => role switch
    {
        UserRole.Owner => "OWNER",
        UserRole.Manager => "MANAGER",
        UserRole.Waiter => "WAITER",
        UserRole.Kitchen => "KITCHEN",
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };
}
