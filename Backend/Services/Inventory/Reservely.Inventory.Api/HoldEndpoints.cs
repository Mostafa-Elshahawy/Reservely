using System.Threading.RateLimiting;
using Reservely.Inventory.Infrastructure.Holds;

namespace Reservely.Inventory.Api;

internal static class HoldEndpoints
{
    private sealed record Transition(Guid ReservationId, string? Reason);

    public static void MapHoldEndpoints(this WebApplication app)
    {
        var access = app.Services.GetRequiredService<InternalAccess>();
        var routes = app.MapGroup("/internal/inventory/holds").AddEndpointFilter(access.ForReservations);
        routes.MapGet("/ready", async Task<IResult> (Inventory.Infrastructure.Persistence.InventoryDbContext db, CancellationToken ct) =>
            await db.Database.CanConnectAsync(ct) ? Results.NoContent() : Results.StatusCode(503));
        routes.MapPost("", async Task<IResult> (CreateHold command, HoldStore store,
            PartitionedRateLimiter<int> limiter, CancellationToken ct) =>
        {
            using var admission = await limiter.AcquireAsync(command.FlightId, cancellationToken: ct);
            if (!admission.IsAcquired) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            return Respond(await store.CreateAsync(command, ct));
        });
        routes.MapGet("/by-reservation/{reservationId:guid}", async (Guid reservationId, HoldStore store, CancellationToken ct) =>
            await store.LookupAsync(reservationId, ct) is { } result ? Results.Ok(result) : Results.NotFound());
        routes.MapPost("/{holdId:guid}/confirm", async (Guid holdId, Transition command, HoldStore store, CancellationToken ct) =>
            Respond(await store.TransitionAsync(holdId, command.ReservationId, "confirm", ct)));
        routes.MapPost("/{holdId:guid}/release", async (Guid holdId, Transition command, HoldStore store, CancellationToken ct) =>
            command.Reason is "abandonment" or "cancellation"
                ? Respond(await store.TransitionAsync(holdId, command.ReservationId, command.Reason, ct))
                : Results.BadRequest(new { code = "invalid" }));
    }

    private static IResult Respond(HoldResult result) => Results.Json(result, statusCode: result.Code switch
    {
        null => result.Created ? 201 : 200,
        "invalid" => 400,
        "not_found" => 404,
        _ => 409
    });
}
