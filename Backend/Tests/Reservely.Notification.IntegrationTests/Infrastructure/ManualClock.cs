namespace Reservely.Notification.IntegrationTests.Infrastructure;

internal sealed class ManualClock : TimeProvider
{
    private readonly HashSet<ManualTimer> timers = [];
    private DateTimeOffset now = NoticeFixture.Now;

    public override DateTimeOffset GetUtcNow()
    {
        lock (timers) return now;
    }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => GetUtcNow().UtcTicks;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    public DateTimeOffset? NextDueUtc
    {
        get { lock (timers) return timers.MinBy(timer => timer.Due)?.Due; }
    }

    public void Advance(TimeSpan interval)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(interval.Ticks);
        lock (timers) now += interval;
        while (true)
        {
            ManualTimer? timer;
            lock (timers)
            {
                timer = timers.MinBy(t => t.Due);
                if (timer == null || timer.Due > now) return;
                timers.Remove(timer);
            }
            timer.Fire();
        }
    }

    // Delay and timeout cancellation both use one-shot timers.
    private sealed class ManualTimer(ManualClock clock, TimerCallback callback, object? state) : ITimer
    {
        private bool disposed;
        public DateTimeOffset Due { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (period > TimeSpan.Zero) throw new NotSupportedException("Only one-shot timers are supported.");
            lock (clock.timers)
            {
                if (disposed) return false;
                clock.timers.Remove(this);
                if (dueTime != Timeout.InfiniteTimeSpan)
                {
                    Due = clock.now + dueTime;
                    clock.timers.Add(this);
                }
                return true;
            }
        }

        public void Fire() => callback(state);

        public void Dispose()
        {
            lock (clock.timers)
            {
                disposed = true;
                clock.timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
