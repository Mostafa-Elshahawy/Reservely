using Reservely.Notification.IntegrationTests.Infrastructure;
using Reservely.Notification.Worker.Domain;
using Reservely.Notification.Worker.Persistence;
using static Reservely.Notification.IntegrationTests.Infrastructure.NoticeFixture;

namespace Reservely.Notification.IntegrationTests;

public sealed class AttemptStoreTests : IDisposable
{
    private readonly NotificationDatabase database = new();
    private readonly ManualClock clock = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private AttemptStore Store => new(database, clock);

    private async Task<Guid> Register(bool cancelled = false) =>
        (await new DeliveryStore(database).RegisterAsync(
            ReservationNotice.Parse(Queue, Message(cancelled)), new byte[32], Now, Ct)).DeliveryId;

    private async Task<AttemptClaim> Claim(Guid id) =>
        Assert.IsType<AttemptClaim>((await Store.ClaimAsync(id, Ct)).Claim);

    [Fact]
    public async Task CompetingClaimWaitsAndReplayAfterCommittedSuccessDoesNotResend()
    {
        var id = await Register();
        var first = await Claim(id);
        Assert.Equal(new AttemptClaim(id, 1, 1, first.Token, Now.AddSeconds(30)), first);
        Assert.NotEqual(Guid.Empty, first.Token);
        Assert.Equal(new AttemptDecision(DeliveryState.InFlight, WaitUntilUtc: Now.AddSeconds(30)),
            await Store.ClaimAsync(id, Ct));
        var done = await Store.FinishAsync(id, first.Token, new(SendOutcome.Simulated, "opaque"), Ct);
        Assert.Equal(new AttemptDecision(DeliveryState.Simulated), done);
        Assert.Equal(done, await Store.ClaimAsync(id, Ct));
        using var db = database.CreateDbContext();
        Assert.Equal("opaque", Assert.Single(db.Deliveries).ProviderReceipt);
        Assert.Equal("Simulated", Assert.Single(db.Attempts).Outcome);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExpiryAtBoundaryQuarantinesEvenIfOwnerReportsSuccess(bool recoverFirst)
    {
        var id = await Register();
        var claim = await Claim(id);
        clock.Advance(TimeSpan.FromSeconds(30));
        var uncertain = new AttemptDecision(DeliveryState.Uncertain);
        if (recoverFirst) Assert.Equal(uncertain, await Store.ClaimAsync(id, Ct));
        Assert.Equal(uncertain, await Store.FinishAsync(id, claim.Token, new(SendOutcome.Simulated, "late"), Ct));
        Assert.Equal(uncertain, await Store.ClaimAsync(id, Ct));
        using var db = database.CreateDbContext();
        Assert.Null(Assert.Single(db.Deliveries).ProviderReceipt);
        Assert.Equal("claim_expired", Assert.Single(db.Attempts).ReasonCode);
    }

    [Fact]
    public async Task RestartPreservesRemainingDelayAndBudgetAndFencesOldTokens()
    {
        var id = await Register();
        Guid? old = null;
        for (var ordinal = 1; ordinal <= 4; ordinal++)
        {
            var claim = await Claim(id);
            Assert.Equal(ordinal, claim.Ordinal);
            if (old.HasValue)
            {
                Assert.NotEqual(old.Value, claim.Token);
                var stale = await Store.FinishAsync(id, old.Value, new(SendOutcome.Permanent), Ct);
                Assert.Equal(DeliveryState.InFlight, stale.State);
                Assert.Null(stale.Claim);
            }
            old = claim.Token;
            clock.Advance(TimeSpan.FromSeconds(3));
            var next = await Store.FinishAsync(id, claim.Token, new(SendOutcome.Transient), Ct);
            if (ordinal == 4)
            {
                Assert.Equal(new AttemptDecision(DeliveryState.Rejected), next);
                break;
            }
            var delay = TimeSpan.FromSeconds(new[] { 1, 2, 4 }[ordinal - 1]);
            Assert.Equal(new AttemptDecision(DeliveryState.Pending,
                WaitUntilUtc: clock.GetUtcNow().UtcDateTime + delay), next);
            clock.Advance(delay / 2);
            Assert.Equal(next, await Store.ClaimAsync(id, Ct));
            clock.Advance(delay / 2);
        }
        Assert.Equal(new AttemptDecision(DeliveryState.Rejected), await Store.ClaimAsync(id, Ct));
        using var db = database.CreateDbContext();
        Assert.Equal([1, 2, 3, 4], db.Attempts.OrderBy(a => a.Ordinal).Select(a => a.Ordinal).ToArray());
        Assert.All(db.Attempts, a => Assert.Equal(a.StartedUtc.AddSeconds(3), a.FinishedUtc));
    }

    [Theory]
    [InlineData(SendOutcome.Simulated, DeliveryState.Simulated)]
    [InlineData(SendOutcome.Uncertain, DeliveryState.Uncertain)]
    [InlineData(SendOutcome.Permanent, DeliveryState.Rejected)]
    [InlineData(SendOutcome.Transient, DeliveryState.Suppressed)]
    public async Task CancellationDuringCallPreservesResultAndStopsRetries(SendOutcome outcome, DeliveryState state)
    {
        var id = await Register();
        var claim = await Claim(id);
        var cancellation = await Register(true);
        var result = new SendResult(outcome, outcome == SendOutcome.Simulated ? "accepted" : null);
        var finished = await Store.FinishAsync(id, claim.Token, result, Ct);
        Assert.Equal(new AttemptDecision(state), finished);
        Assert.Equal(finished, await Store.ClaimAsync(id, Ct));
        using var db = database.CreateDbContext();
        Assert.Equal(outcome.ToString(), Assert.Single(db.Attempts).Outcome);
        Assert.Equal(result.Receipt, db.Deliveries.Single(d => d.Id == id).ProviderReceipt);
        Assert.Equal(2, (await Claim(cancellation)).Revision);
    }

    [Fact]
    public async Task ManualTimeDrivesDelayAndTimeout()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5), clock);
        var delay = Task.Delay(TimeSpan.FromSeconds(1), clock, Ct);
        Assert.False(delay.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(delay.IsCompletedSuccessfully);
        await delay;
        Assert.False(timeout.IsCancellationRequested);
        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.True(timeout.IsCancellationRequested);
    }

    [Theory]
    [InlineData(SendOutcome.Simulated, DeliveryState.Simulated)]
    [InlineData((SendOutcome)99, DeliveryState.Uncertain)]
    public async Task UnsafeReceiptIsDiscardedAndUnknownOutcomesAreQuarantined(SendOutcome outcome, DeliveryState expected)
    {
        var id = await Register();
        var claim = await Claim(id);
        var decision = await Store.FinishAsync(id, claim.Token, new(outcome, "address@example.com"), Ct);
        Assert.Equal(new AttemptDecision(expected), decision);
        using var db = database.CreateDbContext();
        Assert.Null(Assert.Single(db.Deliveries).ProviderReceipt);
    }

    public void Dispose() => database.Dispose();
}
