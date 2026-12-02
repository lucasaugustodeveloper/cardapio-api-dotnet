using Cardapio.Api.Http;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class CorrelationIdMiddlewareTests
{
    [Fact]
    public async Task Invoke_puts_the_selected_identifier_in_the_logging_scope()
    {
        var logger = new RecordingLogger<CorrelationIdMiddleware>();
        var context = new DefaultHttpContext();
        context.Request.Headers[CorrelationIdMiddleware.HeaderName] = "request-id_2026";
        var middleware = new CorrelationIdMiddleware(_ => Task.CompletedTask, logger);

        await middleware.InvokeAsync(context);

        var scope = Assert.IsAssignableFrom<IEnumerable<KeyValuePair<string, object?>>>(logger.Scopes.Single());
        Assert.Contains(scope, pair => pair.Key == "CorrelationId" && Equals(pair.Value, "request-id_2026"));
    }

    [Fact]
    public async Task Invoke_generates_an_identifier_when_the_incoming_identifier_is_too_long()
    {
        var logger = new RecordingLogger<CorrelationIdMiddleware>();
        var context = new DefaultHttpContext();
        context.Request.Headers[CorrelationIdMiddleware.HeaderName] = new string('a', 65);
        var middleware = new CorrelationIdMiddleware(_ => Task.CompletedTask, logger);

        await middleware.InvokeAsync(context);

        Assert.Matches("^[a-f0-9]{32}$", context.TraceIdentifier);
        Assert.NotEqual(new string('a', 65), context.TraceIdentifier);
    }
}
