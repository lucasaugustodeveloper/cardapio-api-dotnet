using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Cardapio.Application.Menu;
using Cardapio.Application.Orders;
using Cardapio.Application.Tables;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;

namespace Cardapio.Api.Http;

public sealed class ApiErrorMiddleware(RequestDelegate next, ILogger<ApiErrorMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception exception)
        {
            if (context.Response.HasStarted)
            {
                logger.LogError(
                    "API request failed after response started. CorrelationId={CorrelationId}, ExceptionType={ExceptionType}",
                    context.TraceIdentifier,
                    exception.GetType().Name);
                return;
            }

            var response = MapException(exception);
            if (response.StatusCode == StatusCodes.Status500InternalServerError)
            {
                logger.LogError(
                    "Unhandled API exception. CorrelationId={CorrelationId}, ExceptionType={ExceptionType}",
                    context.TraceIdentifier,
                    exception.GetType().Name);
            }

            await WriteErrorAsync(context, response);
        }
    }

    public static ApiErrorResponse MapException(Exception exception)
    {
        if (exception is ApiException apiException)
        {
            return new ApiErrorResponse(
                apiException.StatusCode,
                apiException.Message,
                ReasonPhrases.GetReasonPhrase(apiException.StatusCode),
                apiException.Code);
        }

        if (exception is MenuOperationException menuException)
        {
            return new ApiErrorResponse(
                menuException.StatusCode,
                menuException.Message,
                ReasonPhrases.GetReasonPhrase(menuException.StatusCode));
        }

        if (exception is OrderOperationException orderException)
        {
            return new ApiErrorResponse(
                orderException.StatusCode,
                orderException.Message,
                ReasonPhrases.GetReasonPhrase(orderException.StatusCode),
                orderException.Code,
                orderException.UnavailableProductIds);
        }

        if (exception is TableOperationException tableException)
        {
            return new ApiErrorResponse(
                tableException.StatusCode,
                tableException.Message,
                ReasonPhrases.GetReasonPhrase(tableException.StatusCode));
        }

        if (exception is ValidationException)
        {
            return new ApiErrorResponse(400, "Invalid input.", "Bad Request");
        }

        if (exception is BadHttpRequestException)
        {
            return new ApiErrorResponse(400, "Invalid input.", "Bad Request");
        }

        if (exception is UnauthorizedAccessException)
        {
            return new ApiErrorResponse(401, "Authentication required.", "Unauthorized");
        }

        return new ApiErrorResponse(500, "Internal server error.", "Internal Server Error");
    }

    internal static async Task WriteErrorAsync(HttpContext context, ApiErrorResponse response)
    {
        context.Response.StatusCode = response.StatusCode;
        context.Response.ContentType = "application/json";
        await JsonSerializer.SerializeAsync(
            context.Response.Body,
            response,
            ApiJson.Options,
            context.RequestAborted);
    }
}
