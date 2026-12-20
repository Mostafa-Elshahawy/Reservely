using System.Text.Json;
using Reservely.Contracts;

namespace Reservely.Notification.IntegrationTests.Infrastructure;

internal static class NoticeFixture
{
    public const string Queue = "notification.reservations.v1";
    public static readonly DateTime Now = new(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);

    public static EventEnvelope<JsonElement> Message(bool cancelled = false, int reservationId = 42,
        string userId = "user-1", int flightId = 7) =>
        new(Guid.NewGuid(), cancelled ? nameof(ReservationCancelledV1) : nameof(ReservationConfirmedV1),
            1, "reservation", reservationId, cancelled ? 2 : 1, Now, "test", Guid.NewGuid(), null,
            JsonSerializer.SerializeToElement(new
            {
                reservationId, flightId, userId, flightNumber = "RV42", departureTimeUtc = Now.AddDays(1),
                status = cancelled ? "cancelled" : "confirmed"
            }));
}
