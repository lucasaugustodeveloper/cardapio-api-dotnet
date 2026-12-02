using System.Security.Claims;
using System.Text.Encodings.Web;
using Cardapio.Application.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Cardapio.Api.Authentication;

public sealed class AccessTokenAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IAccessTokenService tokenService,
    IIdentityStore identityStore)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        var token = header[7..].Trim();
        if (token.Length == 0 || !tokenService.TryValidate(token, out var claims))
        {
            return AuthenticateResult.Fail("Invalid access token.");
        }

        var user = await identityStore.FindActiveUserAsync(claims.UserId, Context.RequestAborted);
        if (user is null)
        {
            return AuthenticateResult.Fail("Invalid access token.");
        }

        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Name),
            new Claim(ClaimTypes.Email, user.Email),
            new Claim(ClaimTypes.Role, ToContractRole(user.Role))
        ], Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    private static string ToContractRole(Cardapio.Domain.UserRole role) => role switch
    {
        Cardapio.Domain.UserRole.Owner => "OWNER",
        Cardapio.Domain.UserRole.Manager => "MANAGER",
        Cardapio.Domain.UserRole.Waiter => "WAITER",
        Cardapio.Domain.UserRole.Kitchen => "KITCHEN",
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };
}
