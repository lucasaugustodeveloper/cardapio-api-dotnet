using System.Net.Mail;
using Cardapio.Api.Configuration;
using Cardapio.Api.Http;
using Cardapio.Application.Identity;
using Cardapio.Domain;

namespace Cardapio.Api.Authentication;

public static class AuthEndpointExtensions
{
    public static void MapAuthAndTeamEndpoints(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth").WithTags("Authentication");
        auth.MapPost("/login", LoginAsync).WithApiErrorResponses()
            .Produces<LoginResponse>(200).Produces<ApiErrorResponse>(401);
        auth.MapPost("/refresh", RefreshAsync).WithApiErrorResponses()
            .Produces<LoginResponse>(200).Produces(401);
        auth.MapPost("/logout", LogoutAsync).WithApiErrorResponses().Produces(204);

        var team = api.MapGroup("/team-members").WithTags("Team members")
            .RequireAuthorization("TeamManagers");
        team.MapGet("", ListTeamMembersAsync).WithApiErrorResponses().Produces<TeamMemberResponse[]>(200);
        team.MapPost("", CreateTeamMemberAsync).WithApiErrorResponses()
            .Produces<TeamMemberResponse>(201).Produces<ApiErrorResponse>(409);
    }

    private static async Task<IResult> LoginAsync(
        LoginRequest? request,
        HttpContext http,
        AuthenticationAndTeamService authentication,
        ApiRuntimeSettings settings,
        CancellationToken cancellationToken)
    {
        if (request is null || !ValidEmail(request.Email) || !ValidPassword(request.Password))
        {
            throw new ApiException(400, "Invalid input.");
        }

        var session = await authentication.LoginAsync(request.Email!, request.Password!, cancellationToken);
        if (session is null)
        {
            throw new ApiException(401, "Invalid email or password.");
        }

        SetRefreshCookie(http, session.RefreshToken, settings, session.RefreshExpiresAt);
        return Results.Ok(CreateLoginResponse(session));
    }

    private static async Task<IResult> RefreshAsync(
        HttpContext http,
        AuthenticationAndTeamService authentication,
        ApiRuntimeSettings settings,
        CancellationToken cancellationToken)
    {
        var session = await authentication.RefreshAsync(
            http.Request.Cookies["refresh_token"], cancellationToken);
        if (session is null)
        {
            throw new ApiException(401, "Invalid refresh token.");
        }

        SetRefreshCookie(http, session.RefreshToken, settings, session.RefreshExpiresAt);
        return Results.Ok(CreateLoginResponse(session));
    }

    private static async Task<IResult> LogoutAsync(
        HttpContext http,
        AuthenticationAndTeamService authentication,
        ApiRuntimeSettings settings,
        CancellationToken cancellationToken)
    {
        await authentication.LogoutAsync(http.Request.Cookies["refresh_token"], cancellationToken);
        ClearRefreshCookie(http, settings);
        return Results.NoContent();
    }

    private static async Task<IResult> ListTeamMembersAsync(
        AuthenticationAndTeamService authentication,
        CancellationToken cancellationToken)
    {
        var users = await authentication.ListTeamMembersAsync(cancellationToken);
        return Results.Ok(users.Select(user => new TeamMemberResponse(
            user.Id, user.Name, user.Email, RoleName(user.Role), user.IsActive)).ToArray());
    }

    private static async Task<IResult> CreateTeamMemberAsync(
        TeamMemberRequest? request,
        AuthenticationAndTeamService authentication,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 120
            || !ValidEmail(request.Email) || !ValidPassword(request.Password)
            || !TryParseTeamRole(request.Role, out var role))
        {
            throw new ApiException(400, "Invalid input.");
        }

        var user = await authentication.CreateTeamMemberAsync(
            request.Name, request.Email!, request.Password!, role, cancellationToken);
        if (user is null)
        {
            throw new ApiException(409, "Email is already in use.", "EMAIL_ALREADY_IN_USE");
        }

        return Results.Created($"/api/team-members/{user.Id}",
            new TeamMemberResponse(user.Id, user.Name, user.Email, RoleName(user.Role), user.IsActive));
    }

    private static LoginResponse CreateLoginResponse(AuthenticationSession session) =>
        new(session.AccessToken, "Bearer", 900, session.Role);

    private static void SetRefreshCookie(HttpContext http, string token, ApiRuntimeSettings settings, DateTimeOffset expires) =>
        http.Response.Cookies.Append("refresh_token", token, CookieOptions(settings, expires));

    private static void ClearRefreshCookie(HttpContext http, ApiRuntimeSettings settings) =>
        http.Response.Cookies.Delete("refresh_token", CookieOptions(settings, null));

    private static CookieOptions CookieOptions(ApiRuntimeSettings settings, DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = settings.IsProduction,
        SameSite = settings.AuthCookieSameSite switch
        {
            "Strict" => SameSiteMode.Strict,
            "Lax" => SameSiteMode.Lax,
            "None" => SameSiteMode.None,
            _ => throw new ArgumentOutOfRangeException(nameof(settings))
        },
        Path = "/api/auth",
        Expires = expires,
        IsEssential = true
    };

    private static bool ValidEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Trim().Length > 254)
        {
            return false;
        }

        try
        {
            return new MailAddress(email.Trim()).Address.Equals(email.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool ValidPassword(string? password) => password is { Length: >= 12 and <= 128 };

    private static bool TryParseTeamRole(string? name, out UserRole role)
    {
        role = name switch
        {
            "MANAGER" => UserRole.Manager,
            "WAITER" => UserRole.Waiter,
            "KITCHEN" => UserRole.Kitchen,
            _ => (UserRole)(-1)
        };
        return Enum.IsDefined(role);
    }

    private static string RoleName(UserRole role) => role switch
    {
        UserRole.Owner => "OWNER",
        UserRole.Manager => "MANAGER",
        UserRole.Waiter => "WAITER",
        UserRole.Kitchen => "KITCHEN",
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };

    public sealed record LoginRequest(string? Email, string? Password);
    public sealed record TeamMemberRequest(string? Name, string? Email, string? Password, string? Role);
    public sealed record LoginResponse(string AccessToken, string TokenType, int ExpiresIn, string Role);
    public sealed record TeamMemberResponse(Guid Id, string Name, string Email, string Role, bool IsActive);
}
