using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Cardapio.Api.OpenApi;

public sealed class CardapioOpenApiDocumentTransformer : IOpenApiDocumentTransformer
{
    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context,
        CancellationToken cancellationToken)
    {
        EnsureSecuritySchemes(document);
        return Task.CompletedTask;
    }

    internal static void EnsureSecuritySchemes(OpenApiDocument document)
    {
        var components = document.Components ??= new OpenApiComponents();
        var schemes = components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>(StringComparer.Ordinal);
        schemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "Access JWT obtained from POST /api/auth/login or /api/auth/refresh."
        };
        schemes["RefreshCookie"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Cookie,
            Name = "refresh_token",
            Description = "HttpOnly refresh cookie issued by the authentication endpoints."
        };
        schemes["TableParticipantToken"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-Table-Participant-Token",
            Description = "Participant token returned when entering a table session."
        };
        schemes["OrderTrackingToken"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-Order-Tracking-Token",
            Description = "Tracking token returned once when an order is created."
        };
    }
}

public sealed class CardapioOpenApiOperationTransformer : IOpenApiOperationTransformer
{
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        var description = context.Description;
        var path = description.RelativePath?.Split('?', 2)[0].TrimStart('/') ?? string.Empty;
        var method = description.HttpMethod;
        var metadata = description.ActionDescriptor.EndpointMetadata;
        string? scheme = null;

        if (metadata.OfType<IAuthorizeData>().Any())
        {
            scheme = "Bearer";
        }
        else if (string.Equals(path, "api/auth/refresh", StringComparison.OrdinalIgnoreCase)
                 && string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
        {
            scheme = "RefreshCookie";
        }
        else if (path.StartsWith("api/table-order-sessions/", StringComparison.OrdinalIgnoreCase))
        {
            scheme = "TableParticipantToken";
        }
        else if (path.EndsWith("/participant-cancellation", StringComparison.OrdinalIgnoreCase))
        {
            scheme = "TableParticipantToken";
        }
        else if (path.EndsWith("/tracking", StringComparison.OrdinalIgnoreCase)
                 && path.StartsWith("api/orders/", StringComparison.OrdinalIgnoreCase))
        {
            scheme = "OrderTrackingToken";
        }

        if (scheme is not null)
        {
            var referenceDocument = context.Document ?? new OpenApiDocument();
            CardapioOpenApiDocumentTransformer.EnsureSecuritySchemes(referenceDocument);
            operation.Security ??= [];
            var requirement = new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference(scheme, referenceDocument, null)] = []
            };
            operation.Security.Add(requirement);
        }

        if ((path is "api/auth/refresh" or "api/auth/logout")
            && string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = "Origin",
                In = ParameterLocation.Header,
                Required = true,
                Description = "Must match an exact origin in CORS_ORIGINS.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String }
            });
        }

        if (path.StartsWith("api/tables/resolve/", StringComparison.OrdinalIgnoreCase))
        {
            var tokenParameter = operation.Parameters?.FirstOrDefault(parameter => parameter.Name == "token");
            if (tokenParameter is not null)
                tokenParameter.Description = "Opaque QR token embedded in the frontend path /mesa/{token}.";
        }

        return Task.CompletedTask;
    }
}
