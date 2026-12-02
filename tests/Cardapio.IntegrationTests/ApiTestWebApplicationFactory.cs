using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Cardapio.IntegrationTests;

public sealed class ApiTestWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly Dictionary<string, string?> _originalEnvironment = new(StringComparer.Ordinal);
    private string _environmentName = "Development";

    public string EnvironmentName
    {
        get => _environmentName;
        set
        {
            _environmentName = value;
            SetEnvironment("ASPNETCORE_ENVIRONMENT", value);
        }
    }

    public ApiTestWebApplicationFactory()
    {
        SetEnvironment("ASPNETCORE_ENVIRONMENT", EnvironmentName);
        SetEnvironment("ConnectionStrings__Default", "Server=localhost;Database=CardapioTests;User ID=test;Password=TestOnly!");
        SetEnvironment("JWT_SECRET", "unit-test-secret-that-is-at-least-32-bytes-long");
        SetEnvironment("CORS_ORIGINS", "http://localhost:5173");
        SetEnvironment("NODE_ENV", null);
        SetEnvironment("PORT", null);
        SetEnvironment("AUTH_COOKIE_SAME_SITE", null);
        SetEnvironment("ASPNETCORE_HTTPS_PORT", null);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(EnvironmentName);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        foreach (var (name, value) in _originalEnvironment)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    private void SetEnvironment(string name, string? value)
    {
        if (!_originalEnvironment.ContainsKey(name))
        {
            _originalEnvironment[name] = Environment.GetEnvironmentVariable(name);
        }

        Environment.SetEnvironmentVariable(name, value);
    }
}

[CollectionDefinition("API boundary", DisableParallelization = true)]
public sealed class ApiBoundaryCollection { }
