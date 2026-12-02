using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Cardapio.Api.Configuration;
using Cardapio.Api.Http;
using Cardapio.Application.Security;
using Cardapio.Application.Time;
using Cardapio.Infrastructure.Persistence;
using Cardapio.Infrastructure.Security;
using Cardapio.Infrastructure.Time;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.OpenApi;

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
builder.Services.AddSingleton<IOpaqueTokenService, OpaqueTokenService>();
builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});
builder.Services.AddCors(options => options.AddPolicy("ApiCors", policy =>
    policy.WithOrigins(runtimeSettings.CorsOrigins.ToArray())
        .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE")
        .WithHeaders("Authorization", "Content-Type", "X-Order-Tracking-Token", "X-Table-Participant-Token")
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

app.Run();

public partial class Program { }
