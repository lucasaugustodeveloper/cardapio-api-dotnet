using System.Data.Common;
using System.Globalization;
using Cardapio.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;

namespace Cardapio.Api.Configuration;

public sealed record ApiRuntimeSettings(
    string EnvironmentName,
    int Port,
    IReadOnlyList<string> CorsOrigins,
    string AuthCookieSameSite)
{
    public PersistenceProvider PersistenceProvider { get; init; } = PersistenceProvider.SqlServer;

    public bool IsProduction => EnvironmentName.Equals("Production", StringComparison.OrdinalIgnoreCase);

    public bool IsDevelopment => EnvironmentName.Equals("Development", StringComparison.OrdinalIgnoreCase);

    public static ApiRuntimeSettings Load(IConfiguration configuration, string aspNetEnvironmentName)
    {
        var provider = ParsePersistenceProvider(configuration["Persistence:Provider"]);
        ValidateConnectionString(configuration["ConnectionStrings:Default"], provider);
        ValidateJwtSecret(configuration["JWT_SECRET"]);

        var environmentName = ParseEnvironment(configuration, aspNetEnvironmentName);
        var port = ParsePort(configuration["PORT"]);
        var corsOrigins = ParseCorsOrigins(configuration["CORS_ORIGINS"], environmentName);
        var sameSite = ParseSameSite(configuration, environmentName);
        return new ApiRuntimeSettings(environmentName, port, corsOrigins, sameSite)
        {
            PersistenceProvider = provider
        };
    }

    private static PersistenceProvider ParsePersistenceProvider(string? value) => value switch
    {
        null => PersistenceProvider.SqlServer,
        _ when value.Equals("SqlServer", StringComparison.OrdinalIgnoreCase) => PersistenceProvider.SqlServer,
        _ when value.Equals("PostgreSql", StringComparison.OrdinalIgnoreCase) => PersistenceProvider.PostgreSql,
        _ => throw new ApiConfigurationException("Persistence:Provider")
    };

    private static void ValidateConnectionString(string? value, PersistenceProvider provider)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ApiConfigurationException("ConnectionStrings:Default");
        }

        try
        {
            var connectionString = new DbConnectionStringBuilder { ConnectionString = value };
            var serverKeys = provider == PersistenceProvider.PostgreSql
                ? new[] { "Host" }
                : new[] { "Server", "Data Source", "Address", "Addr", "Network Address" };
            var serverKey = serverKeys
                .FirstOrDefault(connectionString.ContainsKey);

            if (serverKey is null || string.IsNullOrWhiteSpace(Convert.ToString(connectionString[serverKey], CultureInfo.InvariantCulture)))
            {
                throw new ApiConfigurationException("ConnectionStrings:Default");
            }
        }
        catch (ApiConfigurationException)
        {
            throw;
        }
        catch (ArgumentException)
        {
            throw new ApiConfigurationException("ConnectionStrings:Default");
        }
        catch (FormatException)
        {
            throw new ApiConfigurationException("ConnectionStrings:Default");
        }
    }

    private static void ValidateJwtSecret(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || System.Text.Encoding.UTF8.GetByteCount(value) < 32)
        {
            throw new ApiConfigurationException("JWT_SECRET");
        }
    }

    private static string ParseEnvironment(IConfiguration configuration, string aspNetEnvironmentName)
    {
        var nodeEnvironment = configuration["NODE_ENV"];
        var configuredAspNetEnvironment = configuration["ASPNETCORE_ENVIRONMENT"];
        var normalizedAspNetEnvironment = NormalizeAspNetEnvironment(
            configuredAspNetEnvironment ?? aspNetEnvironmentName);

        if (nodeEnvironment is null)
        {
            return normalizedAspNetEnvironment;
        }

        var normalizedNodeEnvironment = nodeEnvironment.Trim().ToLowerInvariant() switch
        {
            "development" => "Development",
            "test" => "Test",
            "production" => "Production",
            _ => throw new ApiConfigurationException("NODE_ENV")
        };

        if (configuredAspNetEnvironment is not null
            && !normalizedNodeEnvironment.Equals(normalizedAspNetEnvironment, StringComparison.OrdinalIgnoreCase))
        {
            throw new ApiConfigurationException("NODE_ENV/ASPNETCORE_ENVIRONMENT");
        }

        return normalizedNodeEnvironment;
    }

    private static string NormalizeAspNetEnvironment(string? value)
    {
        return value?.Trim().ToLowerInvariant() switch
        {
            "development" => "Development",
            "test" => "Test",
            "staging" => "Staging",
            "production" => "Production",
            _ => throw new ApiConfigurationException("ASPNETCORE_ENVIRONMENT")
        };
    }

    private static int ParsePort(string? value)
    {
        if (value is null)
        {
            return 3035;
        }

        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            || port is < 1 or > 65535)
        {
            throw new ApiConfigurationException("PORT");
        }

        return port;
    }

    private static IReadOnlyList<string> ParseCorsOrigins(string? value, string environmentName)
    {
        if (value is null)
        {
            if (environmentName.Equals("Production", StringComparison.OrdinalIgnoreCase))
            {
                throw new ApiConfigurationException("CORS_ORIGINS");
            }

            return ["http://localhost:5173"];
        }

        var values = value.Split(',', StringSplitOptions.None);
        if (values.Length == 0)
        {
            throw new ApiConfigurationException("CORS_ORIGINS");
        }

        var parsedOrigins = new List<string>(values.Length);
        var uniqueOrigins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in values)
        {
            var origin = item.Trim();
            if (!TryParseExactOrigin(origin, out var canonicalOrigin)
                || !uniqueOrigins.Add(canonicalOrigin))
            {
                throw new ApiConfigurationException("CORS_ORIGINS");
            }

            parsedOrigins.Add(canonicalOrigin);
        }

        return parsedOrigins;
    }

    private static bool TryParseExactOrigin(string origin, out string canonicalOrigin)
    {
        canonicalOrigin = string.Empty;

        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(uri.Host)
            || uri.UserInfo.Length > 0
            || uri.Query.Length > 0
            || uri.Fragment.Length > 0
            || uri.AbsolutePath != "/")
        {
            return false;
        }

        var authorityOrigin = uri.GetLeftPart(UriPartial.Authority);
        if (!origin.Equals(authorityOrigin, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        canonicalOrigin = authorityOrigin;
        return true;
    }

    private static string ParseSameSite(IConfiguration configuration, string environmentName)
    {
        var value = configuration["AUTH_COOKIE_SAME_SITE"] ?? "strict";
        var sameSite = value.Trim().ToLowerInvariant() switch
        {
            "strict" => "Strict",
            "lax" => "Lax",
            "none" => "None",
            _ => throw new ApiConfigurationException("AUTH_COOKIE_SAME_SITE")
        };

        if (sameSite == "None"
            && (!environmentName.Equals("Production", StringComparison.OrdinalIgnoreCase)
                || !IsHttpsEnabled(configuration)))
        {
            throw new ApiConfigurationException("AUTH_COOKIE_SAME_SITE");
        }

        return sameSite;
    }

    private static bool IsHttpsEnabled(IConfiguration configuration)
    {
        var httpsPort = configuration["ASPNETCORE_HTTPS_PORT"];
        if (httpsPort is not null)
        {
            if (!int.TryParse(httpsPort, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedPort)
                || parsedPort is < 1 or > 65535)
            {
                throw new ApiConfigurationException("ASPNETCORE_HTTPS_PORT");
            }

            return true;
        }

        var urls = configuration["ASPNETCORE_URLS"] ?? configuration["urls"];
        return urls?.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Any(url => Uri.TryCreate(url, UriKind.Absolute, out var parsedUrl)
                && parsedUrl.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) == true;
    }
}
