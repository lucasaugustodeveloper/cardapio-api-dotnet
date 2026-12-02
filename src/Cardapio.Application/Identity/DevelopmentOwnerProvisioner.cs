using Cardapio.Application.Time;
using Cardapio.Domain;

namespace Cardapio.Application.Identity;

public sealed class DevelopmentOwnerProvisioner(
    IIdentityStore identityStore,
    IPasswordHashingService passwords,
    IClock clock)
{
    public async Task EnsureAsync(string? email, string? password, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(email) || password is not { Length: >= 12 and <= 128 })
        {
            throw new InvalidOperationException("Invalid configuration for 'DevelopmentOwner:Email/Password'.");
        }

        var normalizedEmail = email.Trim().ToLowerInvariant();
        var existing = await identityStore.FindByEmailAsync(normalizedEmail, cancellationToken);
        if (existing is not null)
        {
            EnsureOwner(existing);
            return;
        }

        var owner = new User
        {
            Name = "Local Owner",
            Email = normalizedEmail,
            Role = UserRole.Owner,
            IsActive = true,
            CreatedAt = clock.UtcNow
        };
        owner.PasswordHash = passwords.Hash(owner, password);
        if (await identityStore.AddUserAsync(owner, cancellationToken))
        {
            return;
        }

        var concurrentOwner = await identityStore.FindByEmailAsync(normalizedEmail, cancellationToken);
        if (concurrentOwner is null)
        {
            throw new InvalidOperationException("Invalid configuration for 'DevelopmentOwner:Email'.");
        }
        EnsureOwner(concurrentOwner);
    }

    private static void EnsureOwner(User user)
    {
        if (user.Role != UserRole.Owner)
        {
            throw new InvalidOperationException("Invalid configuration for 'DevelopmentOwner:Email'.");
        }
    }
}
