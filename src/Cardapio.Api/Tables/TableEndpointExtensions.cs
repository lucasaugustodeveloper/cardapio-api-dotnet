using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Cardapio.Api.Http;
using Cardapio.Application.Tables;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace Cardapio.Api.Tables;

public static class TableEndpointExtensions
{
    public static void MapTableEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/tables/resolve/{token}", ResolveAsync).WithName("ResolveTableQr").WithTags("Tables")
            .WithApiErrorResponses().Produces<ResolveTableResponse>(200).Produces(404);
        api.MapPost("/table-order-sessions", JoinAsync).WithName("JoinTableOrderSession").WithTags("Table sessions")
            .WithApiErrorResponses().Produces<JoinedTableSession>(201).Produces(404);

        var managers = api.MapGroup("/tables").RequireAuthorization("Managers").WithTags("Tables");
        managers.MapGet("", ListAsync).WithName("ListTables").WithApiErrorResponses().Produces<TableListItem[]>(200);
        managers.MapPost("", CreateAsync).WithName("CreateTable").WithApiErrorResponses().Produces<CreatedTable>(201);
        managers.MapPatch("/{id:guid}/deactivate", DeactivateAsync).WithName("DeactivateTable").WithApiErrorResponses().Produces(204).Produces(404);
        managers.MapPatch("/{id:guid}/qr-token", RotateAsync).WithName("RotateTableQrToken").WithApiErrorResponses().Produces<CreatedTable>(200).Produces(404);
        managers.MapDelete("/{id:guid}", DeleteAsync).WithName("DeleteTable").WithApiErrorResponses().Produces(204).Produces(404);

        api.MapGet("/table-order-sessions/{sessionId:guid}", GetSessionAsync).WithName("GetTableOrderSession").WithTags("Table sessions")
            .WithApiErrorResponses().Produces<TableSessionView>(200).Produces(401).Produces(404);
        api.MapPost("/table-order-sessions/{sessionId:guid}/items", AddItemAsync).WithName("AddTableBasketItem").WithTags("Table sessions")
            .WithApiErrorResponses().Produces<AddTableItemResponse>(200).Produces(401).Produces(409);
        api.MapPut("/table-order-sessions/{sessionId:guid}/participants/me/observation", UpdateObservationAsync).WithName("UpdateTableParticipantObservation").WithTags("Table sessions")
            .WithApiErrorResponses().Produces<TableSessionView>(200).Produces(401).Produces(409);
        api.MapDelete("/table-order-sessions/{sessionId:guid}/items/{itemId:guid}", DeleteItemAsync).WithName("DeleteTableBasketItem").WithTags("Table sessions")
            .WithApiErrorResponses().Produces(204).Produces(401).Produces(404).Produces(409);
        api.MapPost("/table-order-sessions/{sessionId:guid}/leave", LeaveAsync).WithName("LeaveTableOrderSession").WithTags("Table sessions")
            .WithApiErrorResponses().Produces(204).Produces(401).Produces(409);
        api.MapPost("/table-order-sessions/{sessionId:guid}/orders", SubmitOrderAsync).WithName("SubmitTableParticipantOrder")
            .WithTags("Table sessions").WithApiErrorResponses().Produces<TableOrderView>(201).Produces(401).Produces(404).Produces(409).Produces(422);
        api.MapPost("/table-order-sessions/{sessionId:guid}/confirm", ConfirmOrderAsync).WithName("ConfirmTableParticipantOrder")
            .WithTags("Table sessions").WithApiErrorResponses().Produces<TableOrderView>(201).Produces(401).Produces(404).Produces(409).Produces(422);
        api.MapGet("/table-order-sessions/{sessionId:guid}/account", GetParticipantAccountAsync).WithName("GetParticipantTableAccount")
            .WithTags("Table accounts").WithApiErrorResponses().Produces<TableAccountView>(200).Produces(401).Produces(404).Produces(422);
        api.MapPost("/table-order-sessions/{sessionId:guid}/close-request", RequestAccountCloseAsync).WithName("RequestTableAccountClose")
            .WithTags("Table accounts").WithApiErrorResponses().Produces<TableAccountView>(200).Produces(401).Produces(404).Produces(409).Produces(422);

        var waiterAccounts = api.MapGroup("/tables").RequireAuthorization("WaiterOnly").WithTags("Table accounts");
        waiterAccounts.MapGet("/account-close-requests", GetAccountCloseRequestsAsync).WithName("GetTableAccountCloseRequests")
            .WithApiErrorResponses().Produces<TableAccountCloseRequestView[]>(200).Produces(403).Produces(422);
        waiterAccounts.MapGet("/{tableId:guid}/account", GetWaiterAccountAsync).WithName("GetWaiterTableAccount")
            .WithApiErrorResponses().Produces<TableAccountView>(200).Produces(403).Produces(404).Produces(422);
        waiterAccounts.MapPost("/{tableId:guid}/account/close", CloseAccountAsync).WithName("CloseTableAccount")
            .WithApiErrorResponses().Produces<TableAccountView>(200).Produces(403).Produces(404).Produces(409).Produces(422);

        var operations = api.MapGroup("/tables/{tableId:guid}/orders").RequireAuthorization("Waiters").WithTags("Table orders");
        operations.MapGet("", GetTableOrdersAsync).WithName("GetTableOrders").WithApiErrorResponses()
            .Produces<TableOrdersView>(200).Produces(403).Produces(404);
        operations.MapPost("/send-to-kitchen", SendTableOrdersToKitchenAsync).WithName("SendTableOrdersToKitchen")
            .WithApiErrorResponses().Produces<TableBatchResult>(200).Produces(403).Produces(404).Produces(409);
        operations.MapPost("/cancel", CancelTableOrdersAsync).WithName("CancelTableOrders")
            .WithApiErrorResponses().Produces<TableBatchResult>(200).Produces(403).Produces(404).Produces(409);
    }

    private static async Task<IResult> ResolveAsync(string token, ITableService tables, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) throw InvalidInput();
        var label = await tables.ResolveAsync(token, ct);
        return label is null ? Results.NotFound() : Results.Ok(new ResolveTableResponse(label));
    }

    private static async Task<IResult> ListAsync(string? active, string? from, string? to, ITableService tables, CancellationToken ct)
    {
        var filters = ParseFilters(active, from, to);
        return Results.Ok(await tables.ListAsync(filters, ct));
    }

    private static async Task<IResult> CreateAsync(CreateTableRequest? request, ITableService tables, CancellationToken ct)
    {
        if (!ValidName(request?.Label, 80)) throw InvalidInput();
        var result = await tables.CreateAsync(new NewTable(request!.Label!.Trim()), ct);
        return Results.Created($"/api/tables/{result.Id}", result);
    }

    private static async Task<IResult> DeactivateAsync(Guid id, ITableService tables, CancellationToken ct) =>
        await tables.DeactivateAsync(id, ct) ? Results.NoContent() : Results.NotFound();

    private static async Task<IResult> RotateAsync(Guid id, ITableService tables, CancellationToken ct)
    {
        var result = await tables.RotateQrTokenAsync(id, ct);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> DeleteAsync(Guid id, ITableService tables, CancellationToken ct) =>
        await tables.DeleteAsync(id, ct) ? Results.NoContent() : Results.NotFound();

    private static async Task<IResult> JoinAsync(JoinTableRequest? request, ITableService tables, CancellationToken ct)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.TableToken) || !ValidName(request.Name, 120)) throw InvalidInput();
        var result = await tables.JoinAsync(new TableSessionJoin(request.TableToken, request.Name!.Trim()), ct);
        return result is null ? Results.NotFound() : Results.Created($"/api/table-order-sessions/{result.SessionId}", result);
    }

    private static async Task<IResult> GetSessionAsync(Guid sessionId,
        [FromHeader(Name = "X-Table-Participant-Token")] string? participantToken, ITableService tables, CancellationToken ct)
    {
        var result = await tables.GetSessionAsync(sessionId, ParticipantToken(participantToken), ct);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> AddItemAsync(Guid sessionId, HttpRequest request,
        [FromHeader(Name = "X-Table-Participant-Token")] string? participantToken,
        [FromHeader(Name = "If-Match")] string? ifMatch, ITableService tables, CancellationToken ct)
    {
        var token = ParticipantToken(participantToken);
        var revision = ExpectedRevision(ifMatch);
        AddItemRequest? body;
        try { body = await JsonSerializer.DeserializeAsync<AddItemRequest>(request.Body, ApiJson.Options, ct); }
        catch (JsonException) { throw InvalidInput(); }
        if (body?.ProductId is null || body.ProductId == Guid.Empty || body.Quantity is null or < 1 or > 99
            || body.Observation?.Length > 500) throw InvalidInput();
        var result = await tables.AddItemAsync(sessionId, token, revision,
            new AddTableItem(body.ProductId.Value, body.Quantity.Value, EmptyToNull(body.Observation)), ct);
        return Results.Ok(new AddTableItemResponse(result.View, result.ItemId));
    }

    private static async Task<IResult> UpdateObservationAsync(Guid sessionId, HttpRequest request,
        [FromHeader(Name = "X-Table-Participant-Token")] string? participantToken,
        [FromHeader(Name = "If-Match")] string? ifMatch, ITableService tables, CancellationToken ct)
    {
        var token = ParticipantToken(participantToken);
        var revision = ExpectedRevision(ifMatch);
        UpdateObservationRequest? body;
        try { body = await JsonSerializer.DeserializeAsync<UpdateObservationRequest>(request.Body, ApiJson.Options, ct); }
        catch (JsonException) { throw InvalidInput(); }
        if (body?.Observation is null || body.Observation.Length > 500) throw InvalidInput();
        var result = await tables.UpdateObservationAsync(sessionId, token, revision, body.Observation, ct);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> DeleteItemAsync(Guid sessionId, Guid itemId,
        [FromHeader(Name = "X-Table-Participant-Token")] string? participantToken,
        [FromHeader(Name = "If-Match")] string? ifMatch, ITableService tables, CancellationToken ct)
    {
        var result = await tables.DeleteItemAsync(sessionId, ParticipantToken(participantToken), ExpectedRevision(ifMatch), itemId, ct);
        return result ? Results.NoContent() : Results.NotFound();
    }

    private static async Task<IResult> LeaveAsync(Guid sessionId,
        [FromHeader(Name = "X-Table-Participant-Token")] string? participantToken,
        [FromHeader(Name = "If-Match")] string? ifMatch, ITableService tables, CancellationToken ct)
    {
        await tables.LeaveAsync(sessionId, ParticipantToken(participantToken), ExpectedRevision(ifMatch), ct);
        return Results.NoContent();
    }

    private static async Task<IResult> SubmitOrderAsync(Guid sessionId,
        [FromHeader(Name = "X-Table-Participant-Token")] string? participantToken, ITableService tables, CancellationToken ct)
    {
        var result = await tables.SubmitOrderAsync(sessionId, ParticipantToken(participantToken), ct);
        return Results.Created($"/api/orders/{result.Id}", result);
    }

    private static async Task<IResult> ConfirmOrderAsync(Guid sessionId,
        [FromHeader(Name = "X-Table-Participant-Token")] string? participantToken, ITableService tables, CancellationToken ct)
    {
        var result = await tables.SubmitOrderAsync(sessionId, ParticipantToken(participantToken), ct);
        return Results.Created($"/api/orders/{result.Id}", result with { Confirmed = true });
    }

    private static async Task<IResult> GetTableOrdersAsync(Guid tableId, ITableService tables, CancellationToken ct) =>
        Results.Ok(await tables.GetTableOrdersAsync(tableId, ct));

    private static async Task<IResult> SendTableOrdersToKitchenAsync(Guid tableId, ClaimsPrincipal user, ITableService tables, CancellationToken ct)
    {
        if (!Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            throw new ApiException(401, "Authentication required.");
        return Results.Ok(await tables.SendTableOrdersToKitchenAsync(tableId, userId, Role(user), ct));
    }

    private static async Task<IResult> CancelTableOrdersAsync(Guid tableId, ITableService tables, CancellationToken ct) =>
        Results.Ok(await tables.CancelTableOrdersAsync(tableId, ct));

    private static async Task<IResult> GetParticipantAccountAsync(Guid sessionId,
        [FromHeader(Name = "X-Table-Participant-Token")] string? participantToken, ITableService tables, CancellationToken ct)
    {
        var result = await tables.GetParticipantAccountAsync(sessionId, ParticipantToken(participantToken), ct);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> RequestAccountCloseAsync(Guid sessionId,
        [FromHeader(Name = "X-Table-Participant-Token")] string? participantToken, ITableService tables, CancellationToken ct) =>
        Results.Ok(await tables.RequestAccountCloseAsync(sessionId, ParticipantToken(participantToken), ct));

    private static async Task<IResult> GetAccountCloseRequestsAsync(ITableService tables, CancellationToken ct) =>
        Results.Ok(await tables.GetAccountCloseRequestsAsync(ct));

    private static async Task<IResult> GetWaiterAccountAsync(Guid tableId, ITableService tables, CancellationToken ct) =>
        Results.Ok(await tables.GetWaiterAccountAsync(tableId, ct));

    private static async Task<IResult> CloseAccountAsync(Guid tableId, ClaimsPrincipal user, ITableService tables, CancellationToken ct)
    {
        if (!Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            throw new ApiException(401, "Authentication required.");
        return Results.Ok(await tables.CloseAccountAsync(tableId, userId, ct));
    }

    private static TableFilters ParseFilters(string? active, string? from, string? to)
    {
        bool? parsedActive = null;
        if (active is not null)
        {
            if (!bool.TryParse(active, out var value)) throw InvalidInput();
            parsedActive = value;
        }
        if ((from is null) != (to is null)) throw InvalidInput();
        if (from is null) return new TableFilters(parsedActive, null, null);
        if (!HasExplicitOffset(from) || !HasExplicitOffset(to!)
            || !DateTimeOffset.TryParse(from, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var start)
            || !DateTimeOffset.TryParse(to, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var end)
            || start >= end) throw InvalidInput();
        return new TableFilters(parsedActive, start, end);
    }

    private static string ParticipantToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ApiException(401, "Participant token is required.");
        return value;
    }

    private static string Role(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.Role) ?? string.Empty;

    private static int ExpectedRevision(string? header)
    {
        if (!EntityTagHeaderValue.TryParse(header, out var entityTag) || entityTag.IsWeak
            || entityTag.Tag.Value is not { } tag || tag == "*"
            || !int.TryParse(tag.Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out var revision) || revision < 0)
            throw InvalidInput();
        return revision;
    }

    private static bool ValidName(string? value, int maxLength) => value is not null
        && value.Trim().Length is >= 1 && value.Trim().Length <= maxLength;
    private static string? EmptyToNull(string? value) => string.IsNullOrEmpty(value) ? null : value;
    private static bool HasExplicitOffset(string value) => value.EndsWith('Z') ||
        value.Length >= 6 && (value[^6] == '+' || value[^6] == '-') && value[^3] == ':';
    private static ApiException InvalidInput() => new(400, "Invalid input.");

    public sealed record ResolveTableResponse(string Label);
    public sealed record CreateTableRequest(string? Label);
    public sealed record JoinTableRequest(string? TableToken, string? Name);
    public sealed record AddItemRequest(Guid? ProductId, int? Quantity, string? Observation);
    public sealed record UpdateObservationRequest(string? Observation);
    public sealed record AddTableItemResponse(TableSessionView Session, Guid ItemId);
}
