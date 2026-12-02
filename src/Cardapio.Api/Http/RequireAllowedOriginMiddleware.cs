using Microsoft.AspNetCore.Http;
using Cardapio.Api.Configuration;

namespace Cardapio.Api.Http;

public sealed class RequireAllowedOriginMiddleware(RequestDelegate next, ApiRuntimeSettings settings)
{
    private readonly HashSet<string> _allowedOrigins = new(settings.CorsOrigins, StringComparer.OrdinalIgnoreCase);

    public async Task InvokeAsync(HttpContext context)
    {
        if (IsOriginProtectedRoute(context.Request)
            && (!_allowedOrigins.Contains(context.Request.Headers.Origin.ToString())))
        {
            await ApiErrorMiddleware.WriteErrorAsync(
                context,
                new ApiErrorResponse(403, "Origin is not allowed.", "Forbidden", "ORIGIN_NOT_ALLOWED"));
            return;
        }

        await next(context);
    }

    private static bool IsOriginProtectedRoute(HttpRequest request)
    {
        if (!HttpMethods.IsPost(request.Method))
        {
            return false;
        }

        var path = request.Path.Value;
        return string.Equals(path, "/api/auth/refresh", StringComparison.OrdinalIgnoreCase)
            || string.Equals(path, "/api/auth/logout", StringComparison.OrdinalIgnoreCase);
    }
}
