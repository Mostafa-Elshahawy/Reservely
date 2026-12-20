using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Reservely.Notification.IntegrationTests.Infrastructure;
using Reservely.Notification.Worker.Delivery;
using Reservely.Notification.Worker.Domain;
using Reservely.Notification.Worker.Persistence;
using static Reservely.Notification.IntegrationTests.Infrastructure.NoticeFixture;

namespace Reservely.Notification.IntegrationTests;

public sealed class DeliveryProcessorTests : IDisposable
{
    private readonly NotificationDatabase database = new();
    private readonly ManualClock clock = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private DeliveryProcessor Processor(IEmailSender sender) => new(new(database, clock), sender, clock);

    private async Task<Guid> Register(bool cancelled = false) =>
        (await new DeliveryStore(database).RegisterAsync(
            ReservationNotice.Parse(Queue, Message(cancelled)), new byte[32], Now, Ct)).DeliveryId;

    private async Task WaitForTimer(Task pending, int seconds)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var due = clock.GetUtcNow().AddSeconds(seconds);
        while (clock.NextDueUtc != due)
        {
            Assert.False(pending.IsCompleted);
            deadline.Token.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }

    [Fact]
    public async Task ExpiredClaimNeverDispatchesAfterSlowCommit()
    {
        var id = await Register();
        database.Interceptors = [new CommitDelay(clock, 30)];
        var sender = new ScriptedSender(SendOutcome.Simulated);
        Assert.Equal(DeliveryDecision.Uncertain, await Processor(sender).ProcessAsync(id, Ct));
        Assert.Empty(sender.Calls);
        using var db = database.CreateDbContext();
        Assert.Equal("claim_expired", Assert.Single(db.Attempts).ReasonCode);
    }

    [Fact]
    public async Task SlowCommitLimitsSendToRemainingLease()
    {
        var id = await Register();
        database.Interceptors = [new CommitDelay(clock, 29)];
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sender = new ScriptedSender(async (_, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return new(SendOutcome.Simulated);
        });
        var pending = Processor(sender).ProcessAsync(id, Ct);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3), Ct);
        Assert.Equal(clock.GetUtcNow().AddSeconds(1), clock.NextDueUtc);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(DeliveryDecision.Uncertain, await pending.WaitAsync(TimeSpan.FromSeconds(3), Ct));
    }

    private sealed class CommitDelay(ManualClock clock, int seconds) : DbTransactionInterceptor
    {
        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            clock.Advance(TimeSpan.FromSeconds(seconds));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task LiveRetryBarrierIgnoresUnrelatedTimerAndSurvivesSlowCommit()
    {
        var gate = new NotificationCluster.RetryGate(clock);
        using var unrelated = gate.CreateTimer(_ => { }, null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
        Assert.False(gate.Held.Task.IsCompleted);
        gate.Freeze();
        var due = gate.GetUtcNow().AddSeconds(1);
        clock.Advance(TimeSpan.FromSeconds(3)); // SQL commit outlasts the first retry delay.
        Assert.Equal(TimeSpan.FromSeconds(1), due - gate.GetUtcNow());
        var retry = Task.Delay(due - gate.GetUtcNow(), gate, Ct);
        Assert.True(gate.Held.Task.IsCompleted);
        Assert.False(retry.IsCompleted);
        gate.Release();
        Assert.Equal(clock.GetUtcNow(), gate.GetUtcNow());
        await retry.WaitAsync(TimeSpan.FromSeconds(3), Ct);
    }

    [Fact]
    public async Task RejectionsExhaustAtSevenSecondsWithOneStableKey()
    {
        var id = await Register();
        var offsets = new List<double>();
        var sender = new ScriptedSender((_, _) =>
        {
            offsets.Add((clock.GetUtcNow().UtcDateTime - Now).TotalSeconds);
            return Task.FromResult(new SendResult(SendOutcome.Transient));
        });
        var pending = Processor(sender).ProcessAsync(id, Ct);
        foreach (var seconds in new[] { 1, 2, 4 })
        {
            await WaitForTimer(pending, seconds);
            clock.Advance(TimeSpan.FromSeconds(seconds));
        }
        Assert.Equal(DeliveryDecision.Rejected, await pending.WaitAsync(TimeSpan.FromSeconds(3), Ct));
        Assert.Equal([0d, 1d, 3d, 7d], offsets);
        Assert.All(sender.Calls, call => Assert.Equal(new EmailMessage(id, NoticeKind.Confirmation), call));
    }

    [Fact]
    public async Task ShutdownDuringWaitPreservesRemainingDelayAndRetrySucceeds()
    {
        var id = await Register(true);
        var sender = new ScriptedSender(SendOutcome.Transient, SendOutcome.Simulated);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var pending = Processor(sender).ProcessAsync(id, stop.Token);
        await WaitForTimer(pending, 1);
        clock.Advance(TimeSpan.FromMilliseconds(600));
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        var resumed = Processor(sender).ProcessAsync(id, Ct);
        clock.Advance(TimeSpan.FromMilliseconds(399));
        Assert.Single(sender.Calls);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(DeliveryDecision.Simulated, await resumed.WaitAsync(TimeSpan.FromSeconds(3), Ct));
        Assert.Equal(new EmailMessage(id, NoticeKind.Cancellation), sender.Calls[1]);
    }

    [Fact]
    public async Task PermanentRejectionStopsImmediately()
    {
        var sender = new ScriptedSender(SendOutcome.Permanent);
        Assert.Equal(DeliveryDecision.Rejected, await Processor(sender).ProcessAsync(await Register(), Ct));
        Assert.Single(sender.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterruptedOrTimedOutSendIsUncertainEvenWhenSenderIgnoresCancellation(bool shutdown)
    {
        var id = await Register();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var hung = new TaskCompletionSource<SendResult>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sender = new ScriptedSender((_, _) =>
        {
            started.SetResult();
            return hung.Task;
        });
        var pending = Processor(sender).ProcessAsync(id, stop.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3), Ct);
        clock.Advance(TimeSpan.FromMilliseconds(4999));
        Assert.False(pending.IsCompleted);
        if (shutdown)
        {
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(3), Ct));
        }
        else
        {
            clock.Advance(TimeSpan.FromMilliseconds(1));
            Assert.Equal(DeliveryDecision.Uncertain, await pending.WaitAsync(TimeSpan.FromSeconds(3), Ct));
        }
        hung.SetResult(new(SendOutcome.Simulated));
        Assert.Equal(DeliveryDecision.Uncertain, await Processor(sender).ProcessAsync(id, Ct));
        Assert.Single(sender.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationCanCommitDuringSendOrBackoff(bool duringSend)
    {
        var id = await Register();
        var result = new TaskCompletionSource<SendResult>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sender = new ScriptedSender((_, _) =>
        {
            started.SetResult();
            return result.Task;
        });
        if (!duringSend) result.SetResult(new(SendOutcome.Transient));
        var pending = Processor(sender).ProcessAsync(id, Ct);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3), Ct);
        if (!duringSend) await WaitForTimer(pending, 1);
        Assert.Single(sender.Calls);
        Assert.False(pending.IsCompleted);
        await Register(true);
        if (duringSend) result.SetResult(new(SendOutcome.Simulated));
        else clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(duringSend ? DeliveryDecision.Simulated : DeliveryDecision.Suppressed,
            await pending.WaitAsync(TimeSpan.FromSeconds(3), Ct));
        Assert.Single(sender.Calls);
    }

    [Fact]
    public async Task SimulationLogsOnlyOpaqueKeyAndKindAndExceptionsAreQuarantined()
    {
        var log = new Capture();
        var id = await Register();
        var processor = Processor(new LoggingEmailSender(log));
        Assert.Equal(DeliveryDecision.Simulated, await processor.ProcessAsync(id, Ct));
        Assert.Equal(DeliveryDecision.Simulated, await processor.ProcessAsync(id, Ct));
        using var db = database.CreateDbContext();
        Assert.Equal($"simulated:{id:N}", Assert.Single(db.Deliveries).ProviderReceipt);
        var failure = new ScriptedSender((_, _) => throw new Exception("user-1 RV42 password=secret"));
        Assert.Equal(DeliveryDecision.Uncertain, await Processor(failure).ProcessAsync(await Register(true), Ct));
        Assert.Equal($"Simulated email acceptance {id} Confirmation", Assert.Single(log.Entries));
    }

    [Fact]
    public async Task BlockedInvocationCannotCommitLateAcceptance()
    {
        var id = await Register();
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sender = new ScriptedSender((_, _) =>
        {
            started.SetResult();
            release.Wait(Ct);
            returned.SetResult();
            return Task.FromResult(new SendResult(SendOutcome.Simulated));
        });
        var processor = Processor(sender);
        var pending = Task.Run(() => processor.ProcessAsync(id, Ct), Ct);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3), Ct);
            clock.Advance(TimeSpan.FromSeconds(5));
            Assert.Equal(DeliveryDecision.Uncertain, await pending.WaitAsync(TimeSpan.FromSeconds(3), Ct));
        }
        finally
        {
            release.Set();
            await returned.Task.WaitAsync(TimeSpan.FromSeconds(3), Ct);
        }
        Assert.Equal(DeliveryDecision.Uncertain, await processor.ProcessAsync(id, Ct));
        Assert.Single(sender.Calls);
    }

    private sealed class Capture : ILogger<LoggingEmailSender>
    {
        public List<string> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add(formatter(state, exception) + exception);
    }

    public void Dispose() => database.Dispose();
}
