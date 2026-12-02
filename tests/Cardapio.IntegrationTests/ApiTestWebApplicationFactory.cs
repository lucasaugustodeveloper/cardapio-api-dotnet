using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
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

    public string? DevelopmentOwnerEmail { get; set; }
    public string? DevelopmentOwnerPassword { get; set; }
    private string? _authCookieSameSite;
    public string? AuthCookieSameSite
    {
        get => _authCookieSameSite;
        set
        {
            _authCookieSameSite = value;
            SetEnvironment("AUTH_COOKIE_SAME_SITE", value);
        }
    }

    private string? _httpsPort;
    public string? HttpsPort
    {
        get => _httpsPort;
        set
        {
            _httpsPort = value;
            SetEnvironment("ASPNETCORE_HTTPS_PORT", value);
        }
    }

    public ApiTestWebApplicationFactory()
    {
        SetEnvironment("ASPNETCORE_ENVIRONMENT", EnvironmentName);
        var testConnectionString = LoadTestConnectionString()
            ?? "Server=localhost;Database=CardapioTests;User ID=test;Password=TestOnly!";
        SetEnvironment("ConnectionStrings__Test", testConnectionString);
        SetEnvironment("ConnectionStrings__Default", testConnectionString);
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
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            if (DevelopmentOwnerEmail is not null || DevelopmentOwnerPassword is not null)
            {
                var overrides = new Dictionary<string, string?>();
                AddOverride(overrides, "DevelopmentOwner:Email", DevelopmentOwnerEmail);
                AddOverride(overrides, "DevelopmentOwner:Password", DevelopmentOwnerPassword);
                configuration.AddInMemoryCollection(overrides);
            }
        });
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

    private static string? LoadTestConnectionString()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.Development.json", optional: true)
            .Build();

        return configuration.GetConnectionString("Test");
    }

    private static void AddOverride(IDictionary<string, string?> values, string key, string? value)
    {
        if (value is not null)
        {
            values.Add(key, value);
        }
    }
}

[CollectionDefinition("API boundary", DisableParallelization = true)]
public sealed class ApiBoundaryCollection { }
