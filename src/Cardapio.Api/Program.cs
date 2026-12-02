var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

var api = app.MapGroup("/api");

api.MapGet("", () => Results.Ok(new
    {
        Name = "Cardápio API - .net core",
        Version = "0.1.0",
        Message = "Enjoy then silence..."
    }))
    .WithName("GetApiRoot")
    .WithTags("Foundation");

api.MapGet("/health", () => Results.Ok(new { Status = "ok" }))
    .WithName("GetHealth")
    .WithTags("Foundation");

app.Run();

public partial class Program { }
