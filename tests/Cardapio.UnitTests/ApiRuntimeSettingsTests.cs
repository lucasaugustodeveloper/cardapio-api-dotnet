using Cardapio.Api.Configuration;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class ApiRuntimeSettingsTests
{
    private const string ValidConnectionString = "Server=localhost;Database=Cardapio;User ID=app;Password=LocalOnly!";
    private const string ValidJwtSecret = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void Load_valid_configuration_returns_defaults_and_does_not_expose_secrets()
    {
        var settings = Load(ValidEntries());

        Assert.Equal("Development", settings.EnvironmentName);
        Assert.Equal(3035, settings.Port);
        Assert.Equal(new[] { "http://localhost:5173" }, settings.CorsOrigins);
        Assert.Equal("Strict", settings.AuthCookieSameSite);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-connection-string")]
    [InlineData("User ID=app;Password=never-echo-this")]
    public void Load_missing_or_invalid_sql_server_connection_string_fails_safely(string? connectionString)
    {
        var entries = ValidEntries();
        entries["ConnectionStrings:Default"] = connectionString;

        var error = Assert.Throws<ApiConfigurationException>(() => Load(entries));

        Assert.Contains("ConnectionStrings:Default", error.Message);
        Assert.DoesNotContain("never-echo-this", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_missing_jwt_secret_fails_safely()
    {
        var entries = ValidEntries();
        entries.Remove("JWT_SECRET");

        var error = Assert.Throws<ApiConfigurationException>(() => Load(entries));

        Assert.Contains("JWT_SECRET", error.Message);
        Assert.DoesNotContain(ValidConnectionString, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcde")]
    [InlineData("")]
    public void Load_jwt_secret_shorter_than_32_utf8_bytes_fails(string secret)
    {
        var entries = ValidEntries();
        entries["JWT_SECRET"] = secret;

        var error = Assert.Throws<ApiConfigurationException>(() => Load(entries));

        Assert.Contains("JWT_SECRET", error.Message);
        if (secret.Length > 0)
        {
            Assert.DoesNotContain(secret, error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Load_jwt_secret_of_exactly_32_utf8_bytes_is_accepted()
    {
        var entries = ValidEntries();
        entries["JWT_SECRET"] = new string('s', 32);

        var settings = Load(entries);

        Assert.Equal("Development", settings.EnvironmentName);
    }

    [Fact]
    public void Load_jwt_secret_with_32_utf8_bytes_accepts_multibyte_characters()
    {
        var entries = ValidEntries();
        entries["JWT_SECRET"] = new string('é', 16);

        var settings = Load(entries);

        Assert.Equal("Development", settings.EnvironmentName);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("not-a-port")]
    [InlineData("-1")]
    public void Load_rejects_port_values_outside_the_integer_range(string port)
    {
        var entries = ValidEntries();
        entries["PORT"] = port;

        var error = Assert.Throws<ApiConfigurationException>(() => Load(entries));

        Assert.Contains("PORT", error.Message);
        Assert.DoesNotContain(port, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("65535", 65535)]
    public void Load_accepts_inclusive_port_boundaries(string value, int expected)
    {
        var entries = ValidEntries();
        entries["PORT"] = value;

        Assert.Equal(expected, Load(entries).Port);
    }

    [Theory]
    [InlineData("development", "Development")]
    [InlineData("test", "Test")]
    [InlineData("production", "Production")]
    public void Load_maps_node_environment_to_aspnet_environment(string nodeEnvironment, string expected)
    {
        var entries = ValidEntries();
        entries["NODE_ENV"] = nodeEnvironment;
        entries["CORS_ORIGINS"] = "https://frontend.example.com";

        Assert.Equal(expected, Load(entries).EnvironmentName);
    }

    [Theory]
    [InlineData("preview")]
    [InlineData("")]
    public void Load_rejects_unsupported_node_environment(string nodeEnvironment)
    {
        var entries = ValidEntries();
        entries["NODE_ENV"] = nodeEnvironment;

        Assert.Throws<ApiConfigurationException>(() => Load(entries));
    }

    [Fact]
    public void Load_rejects_conflicting_node_and_aspnet_environments()
    {
        var entries = ValidEntries();
        entries["NODE_ENV"] = "production";
        entries["ASPNETCORE_ENVIRONMENT"] = "Development";

        Assert.Throws<ApiConfigurationException>(() => Load(entries, "Development"));
    }

    [Theory]
    [InlineData("http://localhost:5173, https://frontend.example.com", 2)]
    [InlineData("https://MENU.EXAMPLE.COM", 1)]
    public void Load_accepts_exact_http_and_https_origins(string origins, int count)
    {
        var entries = ValidEntries();
        entries["CORS_ORIGINS"] = origins;

        Assert.Equal(count, Load(entries).CorsOrigins.Count);
    }

    [Theory]
    [InlineData("https://frontend.example.com/path")]
    [InlineData("https://frontend.example.com/")]
    [InlineData("https://frontend.example.com?x=1")]
    [InlineData("https://frontend.example.com#fragment")]
    [InlineData("https://user@frontend.example.com")]
    [InlineData("*")]
    [InlineData("file://frontend.example.com")]
    [InlineData("https://one.example.com,")]
    [InlineData("https://one.example.com, ,https://two.example.com")]
    [InlineData("https://one.example.com,https://one.example.com")]
    public void Load_rejects_non_exact_or_ambiguous_cors_origins(string origins)
    {
        var entries = ValidEntries();
        entries["CORS_ORIGINS"] = origins;

        var error = Assert.Throws<ApiConfigurationException>(() => Load(entries));

        Assert.Contains("CORS_ORIGINS", error.Message);
        Assert.DoesNotContain(origins, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Load_requires_cors_origins_in_production()
    {
        var entries = ValidEntries();
        entries.Remove("CORS_ORIGINS");
        entries["NODE_ENV"] = "production";

        Assert.Throws<ApiConfigurationException>(() => Load(entries));
    }

    [Theory]
    [InlineData("strict", "Strict")]
    [InlineData("Lax", "Lax")]
    public void Load_accepts_supported_cookie_same_site_values(string value, string expected)
    {
        var entries = ValidEntries();
        entries["AUTH_COOKIE_SAME_SITE"] = value;

        Assert.Equal(expected, Load(entries).AuthCookieSameSite);
    }

    [Fact]
    public void Load_rejects_unsupported_cookie_same_site_value()
    {
        var entries = ValidEntries();
        entries["AUTH_COOKIE_SAME_SITE"] = "none-ish";

        Assert.Throws<ApiConfigurationException>(() => Load(entries));
    }

    [Theory]
    [InlineData("Development", null)]
    [InlineData("Development", "443")]
    public void Load_rejects_same_site_none_outside_production(string environment, string? httpsPort)
    {
        var entries = ValidEntries();
        entries["NODE_ENV"] = environment;
        entries["AUTH_COOKIE_SAME_SITE"] = "none";
        entries["CORS_ORIGINS"] = "https://frontend.example.com";
        if (httpsPort is not null)
        {
            entries["ASPNETCORE_HTTPS_PORT"] = httpsPort;
        }

        Assert.Throws<ApiConfigurationException>(() => Load(entries));
    }

    [Fact]
    public void Load_accepts_same_site_none_behind_https_terminating_proxy()
    {
        var entries = ValidEntries();
        entries["NODE_ENV"] = "production";
        entries["CORS_ORIGINS"] = "https://cardapio.netlify.app";
        entries["AUTH_COOKIE_SAME_SITE"] = "none";

        Assert.Equal("None", Load(entries).AuthCookieSameSite);
    }

    [Fact]
    public void Load_rejects_same_site_none_with_http_cors_origin()
    {
        var entries = ValidEntries();
        entries["NODE_ENV"] = "production";
        entries["CORS_ORIGINS"] = "https://cardapio.netlify.app,http://localhost:5173";
        entries["AUTH_COOKIE_SAME_SITE"] = "none";

        Assert.Throws<ApiConfigurationException>(() => Load(entries));
    }

    [Fact]
    public void Load_accepts_same_site_none_with_https_port()
    {
        var entries = ValidEntries();
        entries["NODE_ENV"] = "production";
        entries["CORS_ORIGINS"] = "https://frontend.example.com";
        entries["ASPNETCORE_HTTPS_PORT"] = "443";
        entries["AUTH_COOKIE_SAME_SITE"] = "none";

        Assert.Equal("None", Load(entries).AuthCookieSameSite);
    }

    private static ApiRuntimeSettings Load(Dictionary<string, string?> entries, string aspNetEnvironment = "Development") =>
        ApiRuntimeSettings.Load(new ConfigurationBuilder().AddInMemoryCollection(entries).Build(), aspNetEnvironment);

    private static Dictionary<string, string?> ValidEntries() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["ConnectionStrings:Default"] = ValidConnectionString,
        ["JWT_SECRET"] = ValidJwtSecret
    };
}
