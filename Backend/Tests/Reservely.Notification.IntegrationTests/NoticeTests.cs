using System.Text.Json;
using System.Text.Json.Nodes;
using Reservely.Contracts;
using Reservely.Notification.Worker.Domain;
using static Reservely.Notification.IntegrationTests.Infrastructure.NoticeFixture;

namespace Reservely.Notification.IntegrationTests;

public sealed class NoticeTests
{
    [Theory]
    [InlineData(false, 1, "confirmed")]
    [InlineData(true, 2, "cancelled")]
    public void ParsesReservationFacts(bool cancelled, long revision, string status)
    {
        var message = Message(cancelled);
        var notice = ReservationNotice.Parse(Queue, message);
        Assert.Equal(message.MessageId, notice.MessageId);
        Assert.Equal(42, notice.ReservationId);
        Assert.Equal(revision, notice.Revision);
        Assert.Equal(Now, notice.OccurredAtUtc);
        Assert.Equal(status, notice.Status);
        Assert.Equal(32, notice.FactHash.Length);
    }

    [Fact]
    public void RejectsWrongQueueInventoryAndInvalidMetadata()
    {
        var message = Message();
        Assert.Throws<InvalidDataException>(() => ReservationNotice.Parse(Queue + ".dead", message));
        EventEnvelope<JsonElement>[] invalid =
        [
            message with { AggregateType = "flight", EventType = nameof(FlightUpdatedV1),
                Data = JsonSerializer.SerializeToElement(new { id = 42, revision = 1, isDeleted = true }) },
            message with { AggregateId = 43 },
            Message(reservationId: 0),
            Message(flightId: -1),
            message with { ContractVersion = 2 },
            message with { AggregateRevision = 2 },
            Message(true) with { AggregateRevision = 1 },
            message with { OccurredAtUtc = DateTime.SpecifyKind(Now, DateTimeKind.Unspecified) },
            message with { Data = default }
        ];
        foreach (var item in invalid)
            Assert.Throws<InvalidDataException>(() => ReservationNotice.Parse(Queue, item));
    }

    [Theory]
    [InlineData("reservationId")]
    [InlineData("flightId")]
    [InlineData("userId")]
    [InlineData("flightNumber")]
    [InlineData("departureTimeUtc")]
    [InlineData("status")]
    [InlineData("status", "cancelled")]
    [InlineData("departureTimeUtc", "2026-12-21T10:00:00")]
    public void RejectsMissingOrIncorrectFields(string field, string? value = null)
    {
        var message = Message();
        var data = message.Data.Deserialize<JsonObject>()!;
        if (value is null) data.Remove(field);
        else data[field] = value;
        Assert.Throws<InvalidDataException>(() =>
            ReservationNotice.Parse(Queue, message with { Data = JsonSerializer.SerializeToElement(data) }));
    }

    [Fact]
    public void HashDependsOnlyOnTypedBusinessFields()
    {
        var message = Message();
        var reversed = message.Data.EnumerateObject().Reverse().ToDictionary(p => p.Name, p => p.Value);
        var other = Message() with { OccurredAtUtc = Now.AddMinutes(2), Data = JsonSerializer.SerializeToElement(reversed) };
        var hash = ReservationNotice.Parse(Queue, message).FactHash;
        Assert.Equal(hash, ReservationNotice.Parse(Queue, other).FactHash);
        Assert.NotEqual(hash, ReservationNotice.Parse(Queue, Message(userId: "user-2")).FactHash);
        Assert.NotEqual(hash, ReservationNotice.Parse(Queue, Message(flightId: 8)).FactHash);
    }
}
