using System.Threading.Channels;
using Microsoft.Extensions.Time.Testing;

namespace VsChromiumMcp.Tests;

/// <summary>
/// A clock moved by the test, which can wait until the host has started a timer. Time moved on before that would
/// not count for the timer.
/// </summary>
internal sealed class RecordingClock : FakeTimeProvider {
    private readonly Channel<TimeSpan> _started = Channel.CreateUnbounded<TimeSpan>();

    /// <summary>A due time that timers meet a millisecond early, as the timers of Windows can.</summary>
    public TimeSpan? EarlyDueTime { get; init; }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
        var timer = new Timer(this, base.CreateTimer(callback, state, Adjusted(dueTime), period));
        _started.Writer.TryWrite(dueTime);
        return timer;
    }

    /// <summary>Waits until a timer with the due time was started, and forgets those started before it.</summary>
    public Task WaitForTimerAsync(TimeSpan dueTime) {
        return Hang.Guarded(FindAsync(), $"a timer of {dueTime} to be started");

        async Task FindAsync() {
            while (await _started.Reader.ReadAsync(TestContext.Current.CancellationToken) != dueTime) { }
        }
    }

    private TimeSpan Adjusted(TimeSpan dueTime) {
        return dueTime == EarlyDueTime ? dueTime - TimeSpan.FromMilliseconds(1) : dueTime;
    }

    private sealed class Timer(RecordingClock clock, ITimer timer) : ITimer {
        public bool Change(TimeSpan dueTime, TimeSpan period) {
            var isChanged = timer.Change(clock.Adjusted(dueTime), period);
            clock._started.Writer.TryWrite(dueTime);
            return isChanged;
        }

        public void Dispose() {
            timer.Dispose();
        }

        public ValueTask DisposeAsync() {
            return timer.DisposeAsync();
        }
    }
}
