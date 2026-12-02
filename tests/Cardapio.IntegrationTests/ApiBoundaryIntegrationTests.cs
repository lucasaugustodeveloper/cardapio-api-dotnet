using System.Net;
using System.Text.Json;
using Xunit;

namespace Cardapio.IntegrationTests;

[Collection("API boundary")]
public sealed class ApiBoundaryIntegrationTests : IClassFixture<ApiTestWebApplicationFactory>
{
    private const string AllowedOrigin = "http://localhost:5173";
    private readonly ApiTestWebApplicationFactory _factory;

    public ApiBoundaryIntegrationTests(ApiTestWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Cors_preflight_allows_credentials_and_only_the_documented_headers()
    {
        using var client = _factory.CreateClient();
        using var request = CreatePreflight(AllowedOrigin,
            "authorization,content-type,x-order-tracking-token,x-table-participant-token");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(AllowedOrigin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("true", response.Headers.GetValues("Access-Control-Allow-Credentials").Single());
        var allowedHeaders = response.Headers.GetValues("Access-Control-Allow-Headers").Single();
        Assert.Contains("authorization", allowedHeaders, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("x-order-tracking-token", allowedHeaders, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("x-table-participant-token", allowedHeaders, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("https://attacker.example")]
    [InlineData("http://localhost:5174")]
    public async Task Cors_denied_origin_does_not_receive_allow_headers(string origin)
    {
        using var client = _factory.CreateClient();
        using var request = CreatePreflight(origin, "authorization");

        using var response = await client.SendAsync(request);

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.False(response.Headers.Contains("Access-Control-Allow-Credentials"));
    }

    [Fact]
    public async Task Cors_rejects_a_preflight_request_for_an_undocumented_header()
    {
        using var client = _factory.CreateClient();
        using var request = CreatePreflight(AllowedOrigin, "x-not-allowed");

        using var response = await client.SendAsync(request);

        var allowedHeaders = response.Headers.Contains("Access-Control-Allow-Headers")
            ? string.Join(',', response.Headers.GetValues("Access-Control-Allow-Headers"))
            : string.Empty;
        Assert.DoesNotContain("x-not-allowed", allowedHeaders, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("/api/auth/refresh")]
    [InlineData("/api/auth/logout")]
    public async Task Refresh_and_logout_reject_a_missing_origin(string path)
    {
        using var client = _factory.CreateClient();
        using var response = await client.PostAsync(path, content: null);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(403, body.RootElement.GetProperty("statusCode").GetInt32());
        Assert.Equal("ORIGIN_NOT_ALLOWED", body.RootElement.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("/api/auth/refresh")]
    [InlineData("/api/auth/logout")]
    public async Task Refresh_and_logout_reject_an_unapproved_origin(string path)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add("Origin", "https://attacker.example");

        using var response = await client.SendAsync(request);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("ORIGIN_NOT_ALLOWED", body.RootElement.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("/api/auth/refresh", HttpStatusCode.Unauthorized)]
    [InlineData("/api/auth/logout", HttpStatusCode.NoContent)]
    public async Task Refresh_and_logout_allow_an_exact_approved_origin_to_reach_the_route(string path, HttpStatusCode expectedStatus)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add("Origin", AllowedOrigin);

        using var response = await client.SendAsync(request);

        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal(AllowedOrigin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
    }

    [Fact]
    public async Task Global_rate_limit_allows_100_requests_then_rejects_the_next_request_on_another_route()
    {
        using var factory = new ApiTestWebApplicationFactory();
        using var client = factory.CreateClient();

        for (var requestIndex = 0; requestIndex < 100; requestIndex++)
        {
            using var response = await client.GetAsync("/api");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        using var limitedResponse = await client.GetAsync("/api/health");
        using var body = JsonDocument.Parse(await limitedResponse.Content.ReadAsStringAsync());

        Assert.Equal((HttpStatusCode)429, limitedResponse.StatusCode);
        Assert.Equal(429, body.RootElement.GetProperty("statusCode").GetInt32());
        Assert.Equal("Too many requests.", body.RootElement.GetProperty("message").GetString());
    }

    [Theory]
    [InlineData("client-request_123")]
    [InlineData("a123456789012345678901234567890123456789012345678901234567890123")]
    public async Task Correlation_middleware_returns_a_valid_incoming_identifier(string correlationId)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add("X-Correlation-ID", correlationId);

        using var response = await client.SendAsync(request);

        Assert.Equal(correlationId, response.Headers.GetValues("X-Correlation-ID").Single());
    }

    [Fact]
    public async Task Correlation_middleware_replaces_an_invalid_identifier()
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add("X-Correlation-ID", "contains spaces and unsafe characters");

        using var response = await client.SendAsync(request);

        var returnedId = response.Headers.GetValues("X-Correlation-ID").Single();
        Assert.NotEqual("contains spaces and unsafe characters", returnedId);
        Assert.Matches("^[A-Za-z0-9._-]{1,64}$", returnedId);
    }

    [Fact]
    public void Invalid_startup_configuration_fails_without_echoing_the_jwt_secret()
    {
        const string secret = "startup-secret-must-not-appear-in-error-output";
        var previousSecret = Environment.GetEnvironmentVariable("JWT_SECRET");
        using var factory = new ApiTestWebApplicationFactory();
        try
        {
            Environment.SetEnvironmentVariable("JWT_SECRET", secret[..31]);
            var exception = Record.Exception(() => factory.CreateClient());

            Assert.NotNull(exception);
            Assert.DoesNotContain(secret, exception!.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("JWT_SECRET", previousSecret);
        }
    }

    [Fact]
    public async Task Openapi_describes_error_statuses_and_camel_case_response_schema()
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync("/docs-json");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var rootGet = document.RootElement.GetProperty("paths").GetProperty("/api").GetProperty("get");
        var responses = rootGet.GetProperty("responses");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        foreach (var status in new[] { "400", "401", "403", "409", "422", "429" })
        {
            Assert.True(responses.TryGetProperty(status, out _), $"Expected OpenAPI response {status}.");
        }

        var schemaNames = document.RootElement.GetProperty("components").GetProperty("schemas");
        Assert.Contains(schemaNames.EnumerateObject(), schema =>
            schema.Value.TryGetProperty("properties", out var properties)
            && properties.TryGetProperty("statusCode", out _)
            && properties.TryGetProperty("message", out _)
            && properties.TryGetProperty("error", out _));
    }

    [Fact]
    public async Task Swagger_ui_is_published_at_docs_and_uses_the_api_openapi_document()
    {
        using var client = _factory.CreateClient();

        using var uiResponse = await client.GetAsync("/docs");
        var html = await uiResponse.Content.ReadAsStringAsync();
        using var documentResponse = await client.GetAsync("/swagger/v1/swagger.json");
        using var document = JsonDocument.Parse(await documentResponse.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, uiResponse.StatusCode);
        Assert.Contains("swagger-ui", html, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.OK, documentResponse.StatusCode);
        Assert.True(document.RootElement.GetProperty("paths").TryGetProperty("/api", out _));
    }

    [Fact]
    public async Task Swagger_ui_and_documents_are_not_published_outside_development()
    {
        using var factory = new ApiTestWebApplicationFactory { EnvironmentName = "Production" };
        using var client = factory.CreateClient();

        foreach (var path in new[] { "/docs", "/swagger/v1/swagger.json", "/docs-json" })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    private static HttpRequestMessage CreatePreflight(string origin, string requestedHeaders)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, "/api/health");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", requestedHeaders);
        return request;
    }
}
