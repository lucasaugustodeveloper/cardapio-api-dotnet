using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Cardapio.IntegrationTests;

[Collection("API boundary")]
public sealed class ApiFoundationContractTests : IClassFixture<ApiTestWebApplicationFactory>
{
    private readonly ApiTestWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public ApiFoundationContractTests(ApiTestWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public void Integration_host_uses_the_connection_configured_for_tests()
    {
        var configuration = _factory.Services.GetRequiredService<IConfiguration>();

        Assert.Equal(
            configuration.GetConnectionString("Test"),
            configuration.GetConnectionString("Default"));
    }

    [Fact]
    public async Task Api_root_returns_the_public_api_identity()
    {
        using var response = await _client.GetAsync("/api");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Cardápio API - .net core", body.RootElement.GetProperty("name").GetString());
        Assert.Equal("0.1.0", body.RootElement.GetProperty("version").GetString());
        Assert.Equal("Enjoy then silence...", body.RootElement.GetProperty("message").GetString());
        Assert.Equal(
            new[] { "name", "version", "message" },
            body.RootElement.EnumerateObject().Select(property => property.Name));
    }

    [Fact]
    public async Task Health_returns_only_a_generic_ok_status()
    {
        using var response = await _client.GetAsync("/api/health");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("ok", body.RootElement.GetProperty("status").GetString());
        Assert.Equal("status", body.RootElement.EnumerateObject().Single().Name);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/weatherforecast")]
    public async Task Legacy_or_unprefixed_routes_are_not_published(string path)
    {
        using var response = await _client.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Openapi_lists_the_api_foundation_routes_without_the_sample_route()
    {
        using var response = await _client.GetAsync("/openapi/v1.json");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = document.RootElement.GetProperty("paths");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(paths.TryGetProperty("/api", out _));
        Assert.True(paths.TryGetProperty("/api/health", out _));
        Assert.False(paths.TryGetProperty("/weatherforecast", out _));
    }
}
