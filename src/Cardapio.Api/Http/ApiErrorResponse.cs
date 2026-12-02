namespace Cardapio.Api.Http;

public sealed record ApiErrorResponse(int StatusCode, string Message, string Error, string? Code = null,
    IReadOnlyList<Guid>? UnavailableProductIds = null);
