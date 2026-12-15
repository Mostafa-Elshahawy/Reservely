using Reservely.Contracts;
using Reservely.Messaging;
using Reservely.Reservation.Domain.Entities;
using Reservely.Reservation.Infrastructure.Persistence;
using Booking = Reservely.Reservation.Domain.Entities.Reservation;

namespace Reservely.Reservation.Infrastructure.Messaging;

internal sealed class ReservationEventWriter(ReservationDbContext db)
{
    public void Confirmed(BookingOperation op, Booking booking) =>
        db.OutboxMessages.Add(OutboxMessage.Create(nameof(ReservationConfirmedV1), booking.Id, 1,
            op.BookingId.ToString(), op.Id, new ReservationConfirmedV1(booking.Id, booking.FlightId,
                booking.UserId, booking.FlightNumber, DateTime.SpecifyKind(booking.DepartureTime, DateTimeKind.Utc),
                "confirmed")));

    public void Cancelled(BookingOperation op, Booking booking) =>
        db.OutboxMessages.Add(OutboxMessage.Create(nameof(ReservationCancelledV1), booking.Id, 2,
            op.BookingId.ToString(), op.Id, new ReservationCancelledV1(booking.Id, booking.FlightId,
                booking.UserId, booking.FlightNumber, DateTime.SpecifyKind(booking.DepartureTime, DateTimeKind.Utc),
                "cancelled")));
}
