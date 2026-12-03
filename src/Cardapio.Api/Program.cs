using Cardapio.Api.Authentication;
using Cardapio.Api.Configuration;
using Cardapio.Api.Http;
using Cardapio.Api.Menu;
using Cardapio.Api.Orders;
using Cardapio.Api.Tables;
using Cardapio.Application.Identity;
using Cardapio.Application.Menu;
using Cardapio.Application.Orders;
using Cardapio.Application.Security;
using Cardapio.Application.Time;
using Cardapio.Application.Tables;
using Cardapio.Infrastructure.Persistence;
using Cardapio.Infrastructure.Menu;
using Cardapio.Infrastructure.Orders;
using Cardapio.Infrastructure.Tables;
using Cardapio.Infrastructure.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.OpenApi;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);
var runtimeSettings = ApiRuntimeSettings.Load(builder.Configuration, builder.Environment.EnvironmentName);

if (!string.IsNullOrWhiteSpace(builder.Configuration["PORT"]))
{
    builder.WebHost.UseUrls($"http://0.0.0.0:{runtimeSettings.Port}");
}
else if (string.IsNullOrWhiteSpace(builder.Configuration["urls"])
         && string.IsNullOrWhiteSpace(builder.Configuration["ASPNETCORE_URLS"]))
{
    builder.WebHost.UseUrls($"http://0.0.0.0:{runtimeSettings.Port}");
}

builder.Services.AddOpenApi();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Cardápio API - .net core",
        Version = "v1"
    }));
builder.Services.AddSingleton(runtimeSettings);
builder.Services.AddCardapioPersistence(builder.Configuration.GetConnectionString("Default")!);
builder.Services.AddScoped<IIdentityStore, IdentityStore>();
builder.Services.AddScoped<IMenuService, MenuService>();
builder.Services.AddScoped<IOrderService, OrderService>();
builder.Services.AddScoped<ITableService, TableService>();
builder.Services.AddSingleton<IOpaqueTokenService, OpaqueTokenService>();
builder.Services.AddSingleton<IClock, Cardapio.Infrastructure.Time.SystemClock>();
builder.Services.AddSingleton<PasswordHashingService>();
builder.Services.AddSingleton<IPasswordHashingService>(serviceProvider => serviceProvider.GetRequiredService<PasswordHashingService>());
builder.Services.AddSingleton<IAccessTokenService>(serviceProvider => new AccessTokenService(
    builder.Configuration["JWT_SECRET"]!, serviceProvider.GetRequiredService<IClock>()));
builder.Services.AddScoped<AuthenticationAndTeamService>();
builder.Services.AddScoped<DevelopmentOwnerProvisioner>();
builder.Services.AddAuthentication("Bearer")
    .AddScheme<AuthenticationSchemeOptions, AccessTokenAuthenticationHandler>("Bearer", _ => { });
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("TeamManagers", policy => policy.RequireAuthenticatedUser().RequireRole("OWNER", "MANAGER"));
    options.AddPolicy("OwnerOnly", policy => policy.RequireAuthenticatedUser().RequireRole("OWNER"));
    options.AddPolicy("Managers", policy => policy.RequireAuthenticatedUser().RequireRole("OWNER", "MANAGER"));
    options.AddPolicy("Waiters", policy => policy.RequireAuthenticatedUser().RequireRole("OWNER", "MANAGER", "WAITER"));
    options.AddPolicy("WaiterOnly", policy => policy.RequireAuthenticatedUser().RequireRole("WAITER"));
    options.AddPolicy("Kitchen", policy => policy.RequireAuthenticatedUser().RequireRole("OWNER", "MANAGER", "KITCHEN"));
});
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});
builder.Services.AddCors(options => options.AddPolicy("ApiCors", policy =>
    policy.WithOrigins(runtimeSettings.CorsOrigins.ToArray())
        .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE")
        .WithHeaders("Authorization", "Content-Type", "If-Match", "X-Order-Tracking-Token", "X-Table-Participant-Token")
        .AllowCredentials()));
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(_ =>
        RateLimitPartition.GetFixedWindowLimiter("global", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 100,
            Window = TimeSpan.FromSeconds(60),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
});

var app = builder.Build();

if (runtimeSettings.IsDevelopment)
{
    app.MapOpenApi("/docs-json");
    app.MapOpenApi();
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.RoutePrefix = "docs";
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "Cardápio API v1");
    });
}

app.UseHttpsRedirection();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseStatusCodePages(ApiStatusCodePages.WriteResponseAsync);
app.UseMiddleware<ApiErrorMiddleware>();
app.UseRateLimiter();
app.UseMiddleware<RequireAllowedOriginMiddleware>();
app.UseCors("ApiCors");
app.UseAuthentication();
app.UseAuthorization();

var api = app.MapGroup("/api");

api.MapGet("", () => Results.Ok(new
{
    Name = "Cardápio API - .net core",
    Version = "0.1.0",
    Message = "Enjoy then silence..."
}))
    .WithName("GetApiRoot")
    .WithTags("Foundation")
    .WithApiErrorResponses();

api.MapGet("/health", () => Results.Ok(new { Status = "ok" }))
    .WithName("GetHealth")
    .WithTags("Foundation")
    .WithApiErrorResponses();

api.MapAuthAndTeamEndpoints();
api.MapMenuEndpoints();
api.MapOrderEndpoints();
api.MapTableEndpoints();

if (runtimeSettings.IsDevelopment)
{
    await ProvisionDevelopmentOwnerAsync(app.Services, builder.Configuration);
}

app.Run();

static async Task ProvisionDevelopmentOwnerAsync(IServiceProvider services, IConfiguration configuration)
{
    var email = configuration["DevelopmentOwner:Email"];
    var password = configuration["DevelopmentOwner:Password"];
    if (email is null && password is null)
    {
        return;
    }

    using var scope = services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<DevelopmentOwnerProvisioner>()
        .EnsureAsync(email, password, CancellationToken.None);
}

public partial class Program { }
