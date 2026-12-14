using System.Data.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Reservely.Reservation.Domain.Repositories;
using Reservely.Reservation.Infrastructure.Transactions;
using Booking = Reservely.Reservation.Domain.Entities.Reservation;

namespace Reservely.Reservation.Api.Features;

[ApiController]
[Route("api")]
public sealed class ReservationsController(IReservationRepository repository, BookingWorkflow workflow) : ControllerBase
{
    private string Owner => User.FindFirst("sub")!.Value;

    [Authorize(Roles = "User"), HttpGet("reservations")]
    public async Task<IActionResult> Mine(CancellationToken ct) =>
        Ok((await repository.GetAllForUserAsync(Owner, ct)).Select(Map));

    [Authorize(Roles = "User"), HttpGet("reservations/{id:int}")]
    public async Task<IActionResult> MineById(int id, CancellationToken ct) =>
        Detail(await repository.GetByIdForUserAsync(id, Owner, ct));

    [Authorize(Roles = "Admin"), HttpGet("admin/reservations")]
    public async Task<IActionResult> All(CancellationToken ct) =>
        Ok((await repository.GetAllAsync(ct)).Select(Map));

    [Authorize(Roles = "Admin"), HttpGet("admin/reservations/{id:int}")]
    public async Task<IActionResult> ById(int id, CancellationToken ct) =>
        Detail(await repository.GetByIdAsync(id, ct));

    private IActionResult Detail(Booking? item) =>
        item == null ? NotFound(new { code = "not_found" }) : Ok(Map(item));

    [Authorize(Roles = "User"), HttpPost("reservations")]
    public Task<IActionResult> Create([FromBody] BookingRequest request) => Submit(request, null);

    [Authorize(Roles = "User"), HttpPatch("reservations/{id:int}/cancel")]
    public Task<IActionResult> Cancel(int id) => Submit(null, id);

    private async Task<IActionResult> Submit(BookingRequest? request, int? id)
    {
        var keys = Request.Headers["Idempotency-Key"];
        if (keys.Count != 1 || !Guid.TryParse(keys[0], out var key) || key == Guid.Empty)
            return BadRequest(new { code = "invalid_key" });
        try
        {
            var result = await workflow.SubmitAsync(Owner, key, request, id, HttpContext.RequestAborted);
            if (result.Status == 201) return Created($"/api/reservations/{result.Id}", null);
            if (result.Status == 204) return NoContent();
            if (result.Status == 202) Response.Headers.RetryAfter = "2";
            return StatusCode(result.Status, new { code = result.Code ?? "pending" });
        }
        catch (Exception error) when (error is DbException or DbUpdateException)
        {
            return StatusCode(503, new { code = "storage_unavailable" });
        }
    }

    private static ReservationDto Map(Booking item) => new()
    {
        Id = item.Id, UserId = item.UserId, NumberOfSeats = item.NumberOfSeats,
        ReservationDate = item.ReservationDate, ReservationStatus = item.ReservationStatus,
        Airline = item.Airline, FlightNumber = item.FlightNumber, Status = item.FlightStatusCode,
        Duration = (item.ArrivalTime - item.DepartureTime).ToString(@"hh\:mm"),
        DepartureLounge = item.DepartureLounge, ArrivalLounge = item.ArrivalLounge,
        DepartureTime = item.DepartureTime, ArrivalTime = item.ArrivalTime,
        DepartureAirport = item.DepartureAirportName, ArrivalAirport = item.ArrivalAirportName,
        DepartureCity = item.DepartureCity, DepartureCountry = item.DepartureCountry,
        ArrivalCity = item.ArrivalCity, ArrivalCountry = item.ArrivalCountry,
        FlightClassType = Enum.Parse<FlightClassType>(item.CabinClassCode),
        CreatedAt = item.CreatedAt, UpdatedAt = item.UpdatedAt
    };
}
