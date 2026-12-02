using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Cardapio.Api.Http;
using Cardapio.Application.Orders;

namespace Cardapio.Api.Orders;

public static partial class OrderEndpointExtensions
{
    public static void MapOrderEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/orders", CreateAsync).WithName("CreateOrder").WithTags("Orders")
            .WithApiErrorResponses().Produces<OrderView>(201).Produces(422);

        api.MapGet("/orders/{id:guid}/tracking", TrackingAsync).WithName("GetOrderTracking").WithTags("Orders")
            .WithApiErrorResponses().Produces<OrderTrackingView>(200).Produces(401);
        api.MapPost("/orders/{id:guid}/participant-cancellation", CancelByParticipantAsync)
            .WithName("CancelOrderByParticipant").WithTags("Orders").WithApiErrorResponses()
            .Produces<OrderView>(200).Produces(401).Produces(403).Produces(404).Produces(409);

        var authenticated = api.MapGroup("/orders").RequireAuthorization().WithTags("Orders");
        authenticated.MapGet("", ListAsync).WithName("ListOrders").WithApiErrorResponses().Produces<OrderView[]>(200);
        authenticated.MapGet("/{id:guid}", GetAsync).WithName("GetOrder").WithApiErrorResponses().Produces<OrderView>(200).Produces(404);
        authenticated.MapPatch("/{id:guid}/status", ChangeStatusAsync).WithName("ChangeOrderStatus")
            .WithApiErrorResponses().Produces<OrderView>(200).Produces(400).Produces(403).Produces(409);

        api.MapGet("/orders/summary", SummaryAsync).RequireAuthorization("Managers")
            .WithName("GetOrdersSummary").WithTags("Orders").WithApiErrorResponses().Produces<OrderSummary>(200);
        api.MapGet("/orders/approvals/summary", ApprovalsSummaryAsync).RequireAuthorization("Managers")
            .WithName("GetOrderApprovalsSummary").WithTags("Orders").WithApiErrorResponses().Produces<ApprovalsSummary>(200);
    }

    private static async Task<IResult> CreateAsync(OrderRequest? request, IOrderService orders, CancellationToken cancellationToken)
    {
        Validate(request);
        var result = await orders.CreateAsync(new NewOrder(request!.CustomerName!,
            request.Items!.Select(item => new NewOrderItem(item!.ProductId!.Value, item.Quantity!.Value)).ToArray()), cancellationToken);
        return Results.Created($"/api/orders/{result.Order.Id}", result.Order);
    }

    private static async Task<IResult> TrackingAsync(Guid id,
        [FromHeader(Name = "X-Order-Tracking-Token")] string? trackingToken, IOrderService orders,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(trackingToken)) throw new ApiException(401, "Tracking token is required.");
        var result = await orders.GetTrackingAsync(id, trackingToken, cancellationToken);
        return result is null ? throw new ApiException(401, "Invalid tracking token.") : Results.Ok(result);
    }

    private static async Task<IResult> CancelByParticipantAsync(Guid id,
        [FromHeader(Name = "X-Table-Participant-Token")] string? participantToken, IOrderService orders,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(participantToken)) throw new ApiException(401, "Participant token is required.");
        var result = await orders.CancelByParticipantAsync(id, participantToken, cancellationToken);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> ListAsync(ClaimsPrincipal user, IOrderService orders, CancellationToken cancellationToken)
    {
        return Results.Ok(await orders.ListAsync(Role(user), cancellationToken));
    }

    private static async Task<IResult> GetAsync(Guid id, ClaimsPrincipal user, IOrderService orders, CancellationToken cancellationToken)
    {
        var result = await orders.GetAsync(id, Role(user), cancellationToken);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> ChangeStatusAsync(Guid id, StatusRequest? request, ClaimsPrincipal user,
        IOrderService orders, CancellationToken cancellationToken)
    {
        if (request?.Status is null) throw new ApiException(400, "Invalid input.");
        if (!Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            throw new ApiException(401, "Authentication required.");
        var result = await orders.ChangeStatusAsync(id, request.Status, userId, Role(user), cancellationToken);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> SummaryAsync(string? from, string? to, IOrderService orders,
        Cardapio.Application.Time.IClock clock, CancellationToken cancellationToken)
    {
        var range = ParseRange(from, to);
        return Results.Ok(await orders.GetSummaryAsync(range.From, range.To, clock.UtcNow, cancellationToken));
    }

    private static async Task<IResult> ApprovalsSummaryAsync(string? from, string? to, IOrderService orders,
        Cardapio.Application.Time.IClock clock, CancellationToken cancellationToken)
    {
        var range = ParseRange(from, to);
        return Results.Ok(await orders.GetApprovalsSummaryAsync(range.From, range.To, clock.UtcNow, cancellationToken));
    }

    private static (DateTimeOffset? From, DateTimeOffset? To) ParseRange(string? from, string? to)
    {
        if ((from is null) != (to is null)) throw InvalidInput();
        if (from is null) return (null, null);
        if (!HasExplicitOffset().IsMatch(from) || !HasExplicitOffset().IsMatch(to!)
            || !DateTimeOffset.TryParse(from, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedFrom)
            || !DateTimeOffset.TryParse(to, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedTo)
            || parsedFrom >= parsedTo)
            throw InvalidInput();
        return (parsedFrom, parsedTo);
    }

    private static void Validate(OrderRequest? request)
    {
        if (request is null || !ValidName(request.CustomerName, 120) || request.Items is null
            || request.Items.Count is < 1 or > 50)
            throw InvalidInput();
        foreach (var item in request.Items)
        {
            if (item is null || item.ProductId is null || item.ProductId == Guid.Empty
                || item.Quantity is null or < 1 or > 99)
                throw InvalidInput();
        }
    }

    private static string Role(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.Role) ?? "";
    private static bool ValidName(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= max;
    private static ApiException InvalidInput() => new(400, "Invalid input.");

    [GeneratedRegex("(?:Z|[+-][0-9]{2}:[0-9]{2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HasExplicitOffset();

    public sealed record OrderRequest(string? CustomerName, List<OrderItemRequest?>? Items);
    public sealed record OrderItemRequest(Guid? ProductId, int? Quantity);
    public sealed record StatusRequest(string? Status);
}
