using System.Data;
using Cardapio.Application.Identity;
using Cardapio.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cardapio.Infrastructure.PostgreSql.Persistence;

public sealed class PostgreSqlIdentityStore(PostgreSqlDbContext database) : IIdentityStore
{
    public Task<User?> FindByEmailAsync(string email, CancellationToken cancellationToken) =>
        database.Users.SingleOrDefaultAsync(user => user.Email == email, cancellationToken);

    public Task<User?> FindActiveUserAsync(Guid userId, CancellationToken cancellationToken) =>
        database.Users.AsNoTracking().SingleOrDefaultAsync(
            user => user.Id == userId && user.IsActive, cancellationToken);

    public async Task CreateRefreshFamilyAsync(
        Guid userId,
        string tokenHash,
        DateTimeOffset now,
        DateTimeOffset absoluteExpiresAt,
        DateTimeOffset tokenExpiresAt,
        CancellationToken cancellationToken)
    {
        var family = new RefreshTokenFamily
        {
            UserId = userId,
            CreatedAt = now,
            AbsoluteExpiresAt = absoluteExpiresAt
        };
        family.Tokens.Add(new RefreshToken
        {
            TokenHash = tokenHash,
            CreatedAt = now,
            ExpiresAt = tokenExpiresAt
        });
        database.RefreshTokenFamilies.Add(family);
        await database.SaveChangesAsync(cancellationToken);
    }

    public async Task<RefreshRotationResult> RotateRefreshTokenAsync(
        string currentTokenHash,
        string replacementTokenHash,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var token = await database.RefreshTokens
            .FromSqlInterpolated($"SELECT * FROM \"RefreshTokens\" WHERE \"TokenHash\" = {currentTokenHash} FOR UPDATE")
            .Include(candidate => candidate.Family).ThenInclude(family => family.User)
            .SingleOrDefaultAsync(cancellationToken);
        if (token is null)
        {
            return new RefreshRotationResult(null, null, false);
        }

        if (token.UsedAt is not null)
        {
            token.Family.RevokedAt ??= now;
            var activeTokens = await database.RefreshTokens
                .Where(candidate => candidate.FamilyId == token.FamilyId && candidate.RevokedAt == null)
                .ToListAsync(cancellationToken);
            foreach (var familyToken in activeTokens)
            {
                familyToken.RevokedAt = now;
            }
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new RefreshRotationResult(null, null, true);
        }

        if (token.RevokedAt is not null || token.ExpiresAt <= now
            || token.Family.RevokedAt is not null || token.Family.AbsoluteExpiresAt <= now
            || !token.Family.User.IsActive)
        {
            return new RefreshRotationResult(null, null, false);
        }

        var expiresAt = Min(now.AddDays(7), token.Family.AbsoluteExpiresAt);
        var replacement = new RefreshToken
        {
            FamilyId = token.FamilyId,
            TokenHash = replacementTokenHash,
            CreatedAt = now,
            ExpiresAt = expiresAt
        };
        token.UsedAt = now;
        token.ReplacedByToken = replacement;
        database.RefreshTokens.Add(replacement);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new RefreshRotationResult(token.Family.User, expiresAt, false);
    }

    public async Task RevokeRefreshFamilyAsync(string tokenHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var token = await database.RefreshTokens
            .FromSqlInterpolated($"SELECT * FROM \"RefreshTokens\" WHERE \"TokenHash\" = {tokenHash} FOR UPDATE")
            .Include(candidate => candidate.Family)
            .SingleOrDefaultAsync(cancellationToken);
        if (token is null)
        {
            return;
        }

        token.Family.RevokedAt ??= now;
        foreach (var familyToken in await database.RefreshTokens
                     .Where(candidate => candidate.FamilyId == token.FamilyId && candidate.RevokedAt == null)
                     .ToListAsync(cancellationToken))
        {
            familyToken.RevokedAt = now;
        }
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<User>> ListTeamMembersAsync(CancellationToken cancellationToken) =>
        await database.Users.AsNoTracking()
            .Where(user => user.Role != UserRole.Owner)
            .OrderBy(user => user.Name).ThenBy(user => user.Email)
            .ToArrayAsync(cancellationToken);

    public async Task<bool> AddUserAsync(User user, CancellationToken cancellationToken)
    {
        database.Users.Add(user);
        try
        {
            await database.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (PostgreSqlWriteErrorClassifier.IsUniqueViolation(exception, "IX_Users_Email"))
        {
            database.Entry(user).State = EntityState.Detached;
            return false;
        }
    }

    private static DateTimeOffset Min(DateTimeOffset left, DateTimeOffset right) => left < right ? left : right;
}
