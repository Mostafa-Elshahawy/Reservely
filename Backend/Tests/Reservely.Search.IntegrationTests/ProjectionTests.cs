using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Contracts;
using Reservely.Messaging;
using Reservely.Search.Api.Domain;
using Reservely.Search.Api.Features.IndexFlight;
using Reservely.Search.Api.Infrastructure;
using Xunit;

namespace Reservely.Search.IntegrationTests;

public class ProjectionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateTime Date = new(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
    private static FlightDocumentV1 Flight(long revision, decimal price = 50m) =>
        new(1, revision, "Air", "A1", "Scheduled", "02:00", 1, 2, Date, Date.AddHours(2),
            "CAI", "LHR", "Cairo", "Egypt", "London", "UK", Date.AddDays(-1), null, [new(0, 20, 10, price)]);

    private static Delivery Event(FlightSnapshotV1 snapshot, string type = nameof(FlightUpdatedV1))
    {
        var payload = EventCodec.Encode(new EventEnvelope<object>(Guid.NewGuid(), type, 1, "flight", 1,
            snapshot.Revision, Date, "test", Guid.NewGuid(), null, snapshot));
        return new("search.flights.v1", EventRoutes.For(type, 1), payload, EventCodec.Headers(payload));
    }

    [Fact]
    public async Task Revision_order_and_canonical_hash_protect_live_flights_and_tombstones()
    {
        using var es = new Backend { Conflicts = 1 };
        var writer = es.Writer();
        await using var services = Services(writer);
        var consumer = new InboxConsumer(services.GetRequiredService<IServiceScopeFactory>());
        Assert.Equal(InboxResult.Applied, (await writer.ApplyAsync("live", Flight(0) with
            { DepartureCity = "Alexandria" }, Ct)).Result);
        Assert.Equal(DeliveryDecision.Ack, await consumer.HandleAsync(Event(Flight(2)), Ct));
        Assert.NotEqual(es.Previous, es.Current);
        Assert.NotNull(es.Previous);
        Assert.Equal(DeliveryDecision.Ack, await consumer.HandleAsync(Event(Flight(1)), Ct));
        Assert.Equal(DeliveryDecision.Ack, await consumer.HandleAsync(Event(Flight(2, 50.00m), nameof(InventoryChangedV1)), Ct));
        Assert.Equal(DeliveryDecision.RejectToDeadLetter, await consumer.HandleAsync(Event(Flight(2, 51)), Ct));
        Assert.Equal(DeliveryDecision.Ack, await consumer.HandleAsync(Event(new FlightTombstoneV1(1, 3)), Ct));
        Assert.Equal(DeliveryDecision.Ack, await consumer.HandleAsync(Event(Flight(2)), Ct));
        Assert.True(es.Live.Document!.IsDeleted);
        Assert.Equal(3, es.Live.Document.Revision);
        Assert.NotNull(es.Previous);
        Assert.Null(es.Current);
        Assert.Equal(3, es.Live.Writes);
        Assert.True(es.Conditional);
        await Assert.ThrowsAsync<InvalidDataException>(() => writer.ApplyAsync("live", Flight(-1), Ct));
        await Assert.ThrowsAsync<InvalidDataException>(() => writer.ApplyAsync("live", Flight(4, 50.001m), Ct));
    }

    [Fact]
    public async Task Outage_after_write_requires_search_visibility_and_metadata_repair_on_replay()
    {
        using var es = new Backend { OfflineControl = true };
        await using var services = Services(es.Writer());
        var consumer = new InboxConsumer(services.GetRequiredService<IServiceScopeFactory>());
        var delivery = Event(Flight(2));
        Assert.Equal(DeliveryDecision.LeaveUnacked, await consumer.HandleAsync(delivery, Ct));
        Assert.NotNull(es.Live.Document);
        es.OfflineControl = false;
        es.Hidden = true;
        Assert.Equal(DeliveryDecision.LeaveUnacked, await consumer.HandleAsync(delivery, Ct));
        Assert.Null(es.Current);
        es.Hidden = false;
        Assert.Equal(DeliveryDecision.Ack, await consumer.HandleAsync(delivery, Ct));
        Assert.Equal(es.Live.Document.AppliedAtUtc, es.Live.Control!.ProjectionAsOfUtc);
        Assert.NotNull(es.Current);
        Assert.Equal(1, es.Live.Writes);
    }

    [Fact]
    public async Task Failed_second_target_is_retried_before_more_deliveries()
    {
        using var es = new Backend { FailCandidate = true };
        var inbox = new FlightInbox(es.Writer(), new ProjectionTargets("live", "candidate"));
        await using var services = new ServiceCollection().AddSingleton<IInboxTransaction>(inbox).BuildServiceProvider();
        var consumer = new InboxConsumer(services.GetRequiredService<IServiceScopeFactory>());
        var delivery = Event(Flight(1));
        Assert.Equal(DeliveryDecision.LeaveUnacked, await consumer.HandleAsync(delivery, Ct));
        Assert.Equal(1, es.Live.Writes);
        Assert.Equal(es.Live.Document!.AppliedAtUtc, es.Live.Control!.ProjectionAsOfUtc);
        Assert.Null(es.Candidate.Document);
        Assert.Null(es.Candidate.Control);
        await Assert.ThrowsAsync<InboxUnavailableException>(() => inbox.RecoverAsync(Ct));
        es.FailCandidate = false;
        await inbox.RecoverAsync(Ct);
        Assert.Equal(es.Live.Document.SnapshotHash, es.Candidate.Document!.SnapshotHash);
        Assert.Equal(es.Candidate.Document.AppliedAtUtc, es.Candidate.Control!.ProjectionAsOfUtc);
        Assert.Equal("candidate", es.LastGeneration);
        Assert.Equal(DeliveryDecision.Ack, await consumer.HandleAsync(delivery, Ct));
        Assert.Equal(1, es.Live.Writes);
        Assert.Equal(1, es.Candidate.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Permanent_document_rejection_allows_broker_quarantine_even_after_outage(bool outage)
    {
        using var es = new Backend { DocumentFailure = HttpStatusCode.ServiceUnavailable };
        var inbox = new FlightInbox(es.Writer(), new ProjectionTargets("live"));
        await using var services = new ServiceCollection().AddSingleton<IInboxTransaction>(inbox).BuildServiceProvider();
        var consumer = new InboxConsumer(services.GetRequiredService<IServiceScopeFactory>());
        var delivery = Event(Flight(1) with { Airline = new string('A', 33000) });
        if (outage) Assert.Equal(DeliveryDecision.LeaveUnacked, await consumer.HandleAsync(delivery, Ct));
        es.DocumentFailure = HttpStatusCode.BadRequest;
        es.ErrorType = "document_parsing_exception";
        await inbox.RecoverAsync(Ct);
        Assert.Equal(DeliveryDecision.RejectToDeadLetter, await consumer.HandleAsync(delivery, Ct));
        Assert.Null(es.Live.Document);
        es.DocumentFailure = null;
        await inbox.RecoverAsync(Ct);
        Assert.Null(es.Live.Document);
        Assert.Equal(DeliveryDecision.Ack, await consumer.HandleAsync(Event(Flight(2)), Ct));
    }

    [Theory]
    [InlineData("illegal_argument_exception")]
    [InlineData("invalid_index_name_exception")]
    [InlineData(null)]
    public async Task Unconfirmed_document_error_keeps_delivery_unacknowledged(string? errorType)
    {
        using var es = new Backend { DocumentFailure = HttpStatusCode.BadRequest, ErrorType = errorType };
        await using var services = Services(es.Writer());
        var consumer = new InboxConsumer(services.GetRequiredService<IServiceScopeFactory>());
        var delivery = Event(Flight(1));
        Assert.Equal(DeliveryDecision.LeaveUnacked, await consumer.HandleAsync(delivery, Ct));
        Assert.Null(es.Live.Document);
        es.DocumentFailure = null;
        Assert.Equal(DeliveryDecision.Ack, await consumer.HandleAsync(delivery, Ct));
    }

    private static ServiceProvider Services(ProjectionWriter writer) => new ServiceCollection()
        .AddSingleton<IInboxTransaction>(new FlightInbox(writer, new ProjectionTargets(["live"])))
        .BuildServiceProvider();

    private sealed class Backend : HttpMessageHandler, IProjectionInvalidator
    {
        public sealed class IndexState
        {
            public int Writes;
            public FlightSearchDocument? Document;
            public ProjectionControl? Control;
        }
        public IndexState Live { get; } = new();
        public IndexState Candidate { get; } = new();
        public HttpStatusCode? DocumentFailure;
        public string? ErrorType;
        public int Conflicts;
        public bool FailCandidate;
        public string? LastGeneration;
        public bool OfflineControl, Hidden, Conditional;
        public RouteDate? Previous, Current;

        public ProjectionWriter Writer() => new(new(new(new HttpClient(this) { BaseAddress = new("https://elastic/") })),
            this, TimeProvider.System);

        public Task InvalidateAsync(string generation, RouteDate? previous, RouteDate? current, CancellationToken ct)
        {
            LastGeneration = generation;
            (Previous, Current) = (previous, current);
            return Task.CompletedTask;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            if (FailCandidate && uri.AbsolutePath.StartsWith("/candidate/")) return new(HttpStatusCode.ServiceUnavailable);
            var state = uri.AbsolutePath.StartsWith("/candidate/") ? Candidate : Live;
            bool control = uri.AbsolutePath.EndsWith("_projection");
            if (control && OfflineControl) return new(HttpStatusCode.ServiceUnavailable);
            if (request.Method == HttpMethod.Get)
            {
                object? source = control ? state.Control : state.Document;
                if (source == null || Hidden && uri.Query.Contains("realtime=false"))
                    return new(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { found = false }) };
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new
                    { _source = source, _seq_no = 4, _primary_term = 9, found = true }) };
            }
            if (Conflicts-- > 0) return new(HttpStatusCode.Conflict);
            if (!control && DocumentFailure is { } failure)
                return ErrorType == null ? new(failure) : new(failure)
                    { Content = JsonContent.Create(new { error = new { type = ErrorType } }) };
            if (control) state.Control = await request.Content!.ReadFromJsonAsync<ProjectionControl>(ct);
            else
            {
                if (!uri.Query.Contains("refresh=wait_for")) throw new InvalidOperationException();
                if (state.Document == null && !uri.Query.Contains("op_type=create")) throw new InvalidOperationException();
                if (state.Document != null) Conditional = uri.Query.Contains("if_seq_no=4") && uri.Query.Contains("if_primary_term=9");
                state.Document = await request.Content!.ReadFromJsonAsync<FlightSearchDocument>(ct);
                state.Writes++;
            }
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { _shards = new { failed = 0 } }) };
        }
    }
}
