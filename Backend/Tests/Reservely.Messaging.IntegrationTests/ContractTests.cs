using Reservely.Contracts;

namespace Reservely.Messaging.IntegrationTests;

public class ContractTests
{
    [Fact]
    public void UniqueVersionedBindings()
    {
        Assert.Equal(6, EventRoutes.All.Count);
        Assert.Equal(6, EventRoutes.All.Values.Distinct().Count());
        Assert.All(EventRoutes.All.Values, key => Assert.EndsWith(".v1", key));
    }

    [Theory]
    [InlineData("FlightUpdatedV1")]
    [InlineData("InventoryChangedV1")]
    public void RejectsConflictingRevision(string type)
    {
        var envelope = new EventEnvelope<object>(Guid.NewGuid(), type, 1, "flight", 7, 2,
            DateTime.UtcNow, "abc", Guid.NewGuid(), null, new { id = 7, revision = 1, isDeleted = true });
        Assert.Throws<InvalidDataException>(() => EventCodec.Encode(envelope));
    }

    [Fact]
    public void UnknownVersionAndSensitiveFieldsAreRejected()
    {
        Assert.Throws<InvalidDataException>(() => EventRoutes.For(nameof(FlightPublishedV1), 2));
        var e = new EventEnvelope<object>(Guid.NewGuid(), nameof(ReservationConfirmedV1), 1,
            "reservation", 1, 1, DateTime.UtcNow, "abc", Guid.NewGuid(), null,
            new { reservationId = 1, authorization = "sensitive" });
        Assert.Throws<InvalidDataException>(() => EventCodec.Encode(e));
    }

    [Theory]
    [InlineData("FlightPublishedV1", "inventory.flight.published.v1")]
    [InlineData("FlightUpdatedV1", "inventory.flight.updated.v1")]
    [InlineData("FlightStatusChangedV1", "inventory.flight.status-changed.v1")]
    [InlineData("InventoryChangedV1", "inventory.seats.changed.v1")]
    [InlineData("ReservationConfirmedV1", "reservation.booking.confirmed.v1")]
    [InlineData("ReservationCancelledV1", "reservation.booking.cancelled.v1")]
    public void WireContract(string type, string route)
    {
        var flight = route.StartsWith("inventory.", StringComparison.Ordinal);
        var date = new DateTime(2026, 12, 14, 8, 30, 0, DateTimeKind.Utc);
        var revision = type == nameof(ReservationCancelledV1) ? 2 : 1;
        object data = type switch
        {
            nameof(ReservationConfirmedV1) => new ReservationConfirmedV1(1, 9, "user", "A1", date, "confirmed"),
            nameof(ReservationCancelledV1) => new ReservationCancelledV1(1, 9, "user", "A1", date, "cancelled"),
            _ => new FlightDocumentV1(1, revision, "Air", "A1", "Scheduled", "01:00", 1, 2, date, date.AddHours(1),
                "CAI", "LHR", "Cairo", "Egypt", "London", "UK", date, null, [new(0, 3, 2, 123.45m)])
        };
        var message = new EventEnvelope<object>(Guid.NewGuid(), type, 1, flight ? "flight" : "reservation",
            1, revision, date, "abc", Guid.NewGuid(), null, data);
        var payload = EventCodec.Encode(message);
        var decoded = EventCodec.Decode(payload);
        Assert.Equal(route, EventRoutes.For(decoded.EventType, decoded.ContractVersion));
        Assert.Equal(message.MessageId, decoded.MessageId);
        Assert.Equal(date, decoded.OccurredAtUtc);
        Assert.Equal(DateTimeKind.Utc, decoded.OccurredAtUtc.Kind);
        Assert.Equal(message.CausationId, decoded.CausationId);
        Assert.DoesNotContain("traceParent", EventCodec.Headers(payload).Keys);
        Assert.Equal(payload, EventCodec.Encode(decoded));
        if (flight) Assert.Equal(123.45m, decoded.Data.GetProperty("flightClasses")[0].GetProperty("price").GetDecimal());
        else Assert.Throws<InvalidDataException>(() => EventCodec.Encode(message with { AggregateRevision = 3 }));
    }
}
