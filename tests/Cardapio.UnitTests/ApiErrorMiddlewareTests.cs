using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Cardapio.Api.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class ApiErrorMiddlewareTests
{
    [Theory]
    [InlineData(400, "Invalid input.", "Bad Request")]
    [InlineData(401, "Authentication required.", "Unauthorized")]
    [InlineData(403, "Access denied.", "Forbidden")]
    [InlineData(422, "Value is outside the supported range.", "Unprocessable Entity")]
    public async Task Invoke_maps_standard_api_exceptions_to_the_error_envelope(
        int statusCode,
        string message,
        string error)
    {
        var context = CreateContext();
        var middleware = new ApiErrorMiddleware(
            _ => throw new ApiException(statusCode, message),
            NullLogger<ApiErrorMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        using var body = await ReadBody(context);
        Assert.Equal(statusCode, context.Response.StatusCode);
        Assert.Equal(statusCode, body.RootElement.GetProperty("statusCode").GetInt32());
        Assert.Equal(message, body.RootElement.GetProperty("message").GetString());
        Assert.Equal(error, body.RootElement.GetProperty("error").GetString());
        Assert.False(body.RootElement.TryGetProperty("code", out _));
    }

    [Fact]
    public async Task Invoke_maps_validation_exceptions_to_400_without_echoing_input()
    {
        const string suppliedValue = "private-form-value";
        var context = CreateContext();
        var middleware = new ApiErrorMiddleware(
            _ => throw new ValidationException($"Invalid value: {suppliedValue}"),
            NullLogger<ApiErrorMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        using var body = await ReadBody(context);
        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        Assert.Equal("Invalid input.", body.RootElement.GetProperty("message").GetString());
        Assert.DoesNotContain(suppliedValue, body.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invoke_preserves_a_conflict_code_in_the_error_envelope()
    {
        var context = CreateContext();
        var middleware = new ApiErrorMiddleware(
            _ => throw new ApiException(409, "The resource changed.", "REVISION_CONFLICT"),
            NullLogger<ApiErrorMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        using var body = await ReadBody(context);
        Assert.Equal(StatusCodes.Status409Conflict, context.Response.StatusCode);
        Assert.Equal("REVISION_CONFLICT", body.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Invoke_sanitizes_unexpected_exceptions_and_does_not_echo_the_exception()
    {
        const string secret = "database-password-sentinel";
        var context = CreateContext();
        var middleware = new ApiErrorMiddleware(
            _ => throw new InvalidOperationException(secret),
            NullLogger<ApiErrorMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        using var body = await ReadBody(context);
        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        Assert.Equal("Internal server error.", body.RootElement.GetProperty("message").GetString());
        Assert.DoesNotContain(secret, body.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invoke_logs_only_correlation_and_exception_type_for_unexpected_errors()
    {
        const string secret = "database-password-sentinel";
        var context = CreateContext();
        context.TraceIdentifier = "correlation-safe-123";
        var logger = new RecordingLogger<ApiErrorMiddleware>();
        var middleware = new ApiErrorMiddleware(
            _ => throw new InvalidOperationException(secret),
            logger);

        await middleware.InvokeAsync(context);

        Assert.Contains(logger.Messages, message => message.Contains("correlation-safe-123", StringComparison.Ordinal));
        Assert.Contains(logger.Messages, message => message.Contains("InvalidOperationException", StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Messages, message => message.Contains(secret, StringComparison.Ordinal));
    }

    private static DefaultHttpContext CreateContext()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static async Task<JsonDocument> ReadBody(HttpContext context)
    {
        context.Response.Body.Position = 0;
        return await JsonDocument.ParseAsync(context.Response.Body);
    }
}
