using Microsoft.AspNetCore.Builder;

namespace Cardapio.Api.Http;

public static class ApiEndpointConventionExtensions
{
    public static RouteHandlerBuilder WithApiErrorResponses(this RouteHandlerBuilder builder)
    {
        return builder
            .Produces<ApiErrorResponse>(400, "application/json")
            .Produces<ApiErrorResponse>(401, "application/json")
            .Produces<ApiErrorResponse>(403, "application/json")
            .Produces<ApiErrorResponse>(409, "application/json")
            .Produces<ApiErrorResponse>(422, "application/json")
            .Produces<ApiErrorResponse>(429, "application/json");
    }
}
