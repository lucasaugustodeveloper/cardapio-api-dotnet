using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Diagnostics;

namespace Cardapio.Api.Http;

public static class ApiStatusCodePages
{
    public static async Task WriteResponseAsync(StatusCodeContext context)
    {
        var response = context.HttpContext.Response;
        var error = response.StatusCode switch
        {
            StatusCodes.Status400BadRequest => new ApiErrorResponse(400, "Invalid input.", "Bad Request"),
            StatusCodes.Status401Unauthorized => new ApiErrorResponse(401, "Authentication required.", "Unauthorized"),
            StatusCodes.Status403Forbidden => new ApiErrorResponse(403, "Access denied.", "Forbidden"),
            StatusCodes.Status404NotFound => new ApiErrorResponse(404, "Resource not found.", "Not Found"),
            StatusCodes.Status405MethodNotAllowed => new ApiErrorResponse(405, "Method not allowed.", "Method Not Allowed"),
            StatusCodes.Status409Conflict => new ApiErrorResponse(409, "The request conflicts with the current state.", "Conflict"),
            StatusCodes.Status422UnprocessableEntity => new ApiErrorResponse(422, "Value is outside the supported range.", "Unprocessable Entity"),
            StatusCodes.Status429TooManyRequests => new ApiErrorResponse(429, "Too many requests.", "Too Many Requests"),
            _ => new ApiErrorResponse(500, "Internal server error.", "Internal Server Error")
        };

        await ApiErrorMiddleware.WriteErrorAsync(context.HttpContext, error);
    }
}
