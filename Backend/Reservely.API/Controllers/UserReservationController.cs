using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Reservely.Reservation.Infrastructure.Transactions;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Reserverly.Application.Reservations.Dto;
using Reserverly.Application.Reservations.Queries.GetAllUserReservations;
using Reserverly.Application.Reservations.Queries.GetReservationById;

namespace Reservely.API.Controllers;

[ApiController]
[Route("api/user/{userId}/[controller]")]
[Authorize(Roles = "User")]
public class UserReservationController(IMediator mediator, BookingWorkflow workflow) : ControllerBase
{
    [HttpPost("create")]
    public Task<IActionResult> Create([FromRoute] string userId, [FromBody] BookingRequest command)
        => Submit(userId, command, null);

    [HttpGet("all")]
    public async Task<ActionResult<IEnumerable<ReservationDto>>> GetAll([FromRoute]string userId)
    {
        var reservations = await mediator.Send(new GetAllUserReservationsQuery(userId));
        return Ok(reservations);
    }

    [HttpGet("{id}")]
    public async Task<ActionResult<ReservationDto?>> GetById(
        [FromRoute(Name = "id")] int id,
        [FromRoute] string userId)
    {
        var reservation = await mediator.Send(new GetReservationByIdQuery(id, userId));
        return Ok(reservation);
    }

    [HttpPatch("cancel/{id}")]
    public Task<IActionResult> Cancel([FromRoute] int id, [FromRoute] string userId)
        => Submit(userId, null, id);

    private async Task<IActionResult> Submit(string userId, BookingRequest? command, int? cancelId)
    {
        if (User.FindFirst("sub")?.Value != userId) return Forbid();
        if (!Guid.TryParse(Request.Headers["Idempotency-Key"], out var key))
            return BadRequest(new { code = "invalid_key" });
        try
        {
            var result = await workflow.SubmitAsync(userId, key, command, cancelId, HttpContext.RequestAborted);
            if (result.Status == 201) return CreatedAtAction(nameof(GetById), new { userId, id = result.Id }, null);
            if (result.Status == 204) return NoContent();
            if (result.Status == 202) Response.Headers.RetryAfter = "2";
            return StatusCode(result.Status, new { code = result.Code ?? "pending" });
        }
        catch (Exception e) when (e is DbException or DbUpdateException)
        {
            return StatusCode(503, new { code = "storage_unavailable" });
        }
    }
}
