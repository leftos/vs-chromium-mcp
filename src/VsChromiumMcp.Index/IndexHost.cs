using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace VsChromiumMcp.Index;

/// <summary>
/// Owns the indexer process. It is the only code that starts, stops or talks to it, and it runs the units
/// (a search and what belongs to it) one at a time, in arrival order, each on an index that is up to date.
/// </summary>
public sealed partial class IndexHost {
    private const int ProtocolVersion = 1;
    private const int MaxReruns = 2;
    private const int MaxExits = 3;

    private static readonly TimeSpan CallDeadline = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan NotReadyLimit = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ExitWindow = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ExitGrace = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan KillRetryDelay = TimeSpan.FromSeconds(5);

    private enum Interruption {
        None,
        FilesChanged,
        PartialIndex,
        CancelledByServer,
        ChildStopped,
        ChildCrashed,
    }

    private sealed record Failure(string Message, long Since);

    private readonly record struct Attempt<T>(T? Value, ExceptionDispatchInfo? Error, Interruption Interruption);

    private readonly Func<IIndexChild> _startChild;
    private readonly TimeProvider _clock;
    private readonly Action<string> _log;
    private readonly string _logFile;
    private readonly ITimer _idleTimer;
    private readonly UnitSlot _slot = new();

    // Guards everything below, and the state of the session.
    private readonly Lock _lock = new();
    private readonly List<long> _unaskedExits = [];
    private string[] _roots;
    private Session? _session;
    private Failure? _failure;
    private TaskCompletionSource _changed = NewSignal();
    private bool _isStopped;
    private int _activeCalls;
    private long _idleSince;
    private long? _notReadySince;
    private DateTimeOffset? _lastIndexUpdate;
    private int? _lastExitCode;

    /// <param name="startChild">Starts an indexer process. Called only after the one before has exited.</param>
    /// <param name="roots">The absolute paths of the folders to index.</param>
    /// <param name="clock">Measures every deadline and delay.</param>
    /// <param name="log">Receives what the host does and what went wrong; may be called on any thread, and must not call the host.</param>
    /// <param name="logFile">Where <paramref name="log"/> writes, named in the message of a failed indexer.</param>
    public IndexHost(Func<IIndexChild> startChild, IReadOnlyList<string> roots, TimeProvider clock, Action<string> log, string logFile) {
        _startChild = startChild;
        _roots = [.. roots];
        _clock = clock;
        _log = NeverThrowing(log);
        _logFile = logFile;
        _idleTimer = clock.CreateTimer(_ => StopWhenIdle(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>The state of the indexer now.</summary>
    public IndexHostStatus Status {
        get {
            lock (_lock) {
                return new IndexHostStatus(State, NotReadyReason, _lastIndexUpdate, _lastExitCode);
            }
        }
    }

    private IndexProcessState State =>
        _failure is not null ? IndexProcessState.Failed
        : _session is not null ? IndexProcessState.Running
        : IndexProcessState.Stopped;

    private string? NotReadyReason =>
        _failure is not null ? _failure.Message
        : _session is not null ? _session.NotReadyReason
        : "the indexer is not running";

    /// <summary>
    /// Runs a unit once the index is ready, starting the indexer when it is not running. The unit can be
    /// run again when something interrupted it, so it must have no side effect.
    /// </summary>
    /// <param name="unit">Sends the requests of the unit through the client it is given and returns the answer.</param>
    /// <param name="cancellationToken">Ends the unit; the call returns once the indexer is done with its requests.</param>
    /// <exception cref="IndexUnavailableException">The index was not ready in time, or the indexer failed.</exception>
    /// <exception cref="IndexRequestException">The indexer refused a request of the unit.</exception>
    public async Task<UnitResult<T>> RunUnitAsync<T>(Func<IndexUnitClient, Task<T>> unit, CancellationToken cancellationToken) {
        using var deadline = new CancellationTokenSource(CallDeadline, _clock);
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        BeginCall();
        try {
            await _slot.EnterAsync(wait.Token);
            try {
                return await RunInSlotAsync(unit, wait.Token, cancellationToken);
            } finally {
                _slot.Release();
            }
        } catch (OperationCanceledException ex) when (ex.CancellationToken == wait.Token) {
            cancellationToken.ThrowIfCancellationRequested();
            var reason = Status.NotReadyReason ?? "earlier searches are still running";
            throw new IndexUnavailableException($"The index is not ready ({reason}); use rg for now", ex);
        } finally {
            EndCall();
        }
    }

    /// <summary>Stops the indexer for good and returns when its process has exited. Calls fail from now on.</summary>
    public async Task StopAsync() {
        Session? session;
        lock (_lock) {
            _isStopped = true;
            session = _session;
            session?.RequestStop("the host is stopping");
            Pulse();
        }
        await _idleTimer.DisposeAsync();
        if (session is not null) {
            await session.Ended;
        }
    }

    /// <summary>
    /// Replaces the folders to index and returns when the running process has exited. A unit that was running
    /// is run again; the next process starts with the next call, or at once when calls are waiting.
    /// </summary>
    public async Task RestartAsync(IReadOnlyList<string> roots) {
        Session? session;
        lock (_lock) {
            _roots = [.. roots];
            _failure = null;
            _unaskedExits.Clear();
            session = _session;
            session?.RequestStop("the indexed folders changed");
            Pulse();
        }
        if (session is not null) {
            await session.Ended;
        }
    }

    private void BeginCall() {
        lock (_lock) {
            _activeCalls++;
        }
    }

    private void EndCall() {
        lock (_lock) {
            _activeCalls--;
            if (_activeCalls == 0 && !_isStopped) {
                _idleSince = _clock.GetTimestamp();
                _idleTimer.Change(IdleLimit, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void StopWhenIdle() {
        lock (_lock) {
            if (_activeCalls > 0 || _isStopped) {
                return;
            }
            var left = IdleLimit - _clock.GetElapsedTime(_idleSince);
            if (left > TimeSpan.Zero) {
                // A timer can fire a little early. It counts whole milliseconds, so a rest is rounded up.
                _idleTimer.Change(TimeSpan.FromMilliseconds(Math.Ceiling(left.TotalMilliseconds)), Timeout.InfiniteTimeSpan);
                return;
            }
            _session?.RequestStop("no call came for a while");
        }
    }

    private async Task<UnitResult<T>> RunInSlotAsync<T>(
        Func<IndexUnitClient, Task<T>> unit,
        CancellationToken wait,
        CancellationToken cancellationToken
    ) {
        var reruns = 0;
        var hasCrashed = false;
        while (true) {
            var session = await AdmitAsync(wait);
            var attempt = await AttemptAsync(unit, session, cancellationToken);
            switch (attempt.Interruption) {
                case Interruption.None:
                    attempt.Error?.Throw();
                    return new UnitResult<T>(attempt.Value!, false);
                case Interruption.FilesChanged when reruns == MaxReruns:
                    attempt.Error?.Throw();
                    return new UnitResult<T>(attempt.Value!, true);
                case Interruption.FilesChanged:
                    reruns++;
                    break;
                case Interruption.ChildCrashed when hasCrashed:
                    throw new IndexUnavailableException("this search crashed the indexer");
                case Interruption.ChildCrashed:
                    hasCrashed = true;
                    break;
            }
        }
    }

    // Returns once every response of the unit has been read, so the caller may let the next unit in.
    private async Task<Attempt<T>> AttemptAsync<T>(
        Func<IndexUnitClient, Task<T>> unit,
        Session session,
        CancellationToken cancellationToken
    ) {
        var client = new IndexUnitClient(session.Connection, session.Roots, _clock, () => KillHungSession(session), cancellationToken);
        T? value = default;
        ExceptionDispatchInfo? error = null;
        try {
            value = await unit(client);
        } catch (Exception ex) {
            error = ExceptionDispatchInfo.Capture(ex);
        }
        await client.CloseAsync();
        cancellationToken.ThrowIfCancellationRequested();
        if (client.IsTimedOut) {
            var limit = IndexUnitClient.RequestLimit.TotalSeconds;
            throw new IndexUnavailableException($"the search took longer than {limit} s and was stopped; narrow it or use rg");
        }
        lock (_lock) {
            if (client.IsConnectionLost) {
                session.MarkConnectionLost();
                return new Attempt<T>(value, error, session.IsStopRequested ? Interruption.ChildStopped : Interruption.ChildCrashed);
            }
            var interruption = client.IsCancelledByServer ? Interruption.CancelledByServer : session.InterruptionSinceAdmission;
            return new Attempt<T>(value, error, interruption);
        }
    }

    private void KillHungSession(Session session) {
        lock (_lock) {
            session.RequestKill($"a request was not answered within {IndexUnitClient.RequestLimit.TotalSeconds} s");
            Pulse();
        }
    }

    // Waits until the index is ready, on the state changes, starting or restarting the process as needed.
    private async Task<Session> AdmitAsync(CancellationToken wait) {
        while (true) {
            wait.ThrowIfCancellationRequested();
            Task changed;
            TimeSpan restartIn;
            lock (_lock) {
                ThrowIfUnavailable();
                _session ??= StartSession();
                if (_session.TryAdmit()) {
                    return _session;
                }
                restartIn = RestartWhenStuck(_session);
                changed = _changed.Task;
            }
            using var delay = CancellationTokenSource.CreateLinkedTokenSource(wait);
            await Task.WhenAny(changed, Task.Delay(restartIn, _clock, delay.Token));
            await delay.CancelAsync();
        }
    }

    private void ThrowIfUnavailable() {
        if (_isStopped) {
            throw new IndexUnavailableException("the indexer is shutting down");
        }
        if (_failure is not null) {
            if (_clock.GetElapsedTime(_failure.Since) < RetryDelay) {
                throw new IndexUnavailableException(_failure.Message);
            }
            _failure = null;
        }
        if (_roots.Length == 0) {
            throw new IndexUnavailableException("no folder is indexed");
        }
    }

    private Session StartSession() {
        IIndexChild child;
        try {
            child = _startChild();
        } catch (Exception ex) {
            _log($"starting the indexer failed: {ex}");
            throw new IndexUnavailableException($"the indexer could not be started: {ex.Message}", ex);
        }
        _notReadySince = null;
        var session = new Session(this, child, _roots);
        session.Start();
        return session;
    }

    // The time runs from the first call that had to wait, and goes on over the gaps between calls.
    private TimeSpan RestartWhenStuck(Session session) {
        _notReadySince ??= _clock.GetTimestamp();
        var left = NotReadyLimit - _clock.GetElapsedTime(_notReadySince.Value);
        if (left > TimeSpan.Zero) {
            return left;
        }
        session.RequestStop($"the index was not ready for {NotReadyLimit.TotalMinutes} minutes ({session.NotReadyReason})");
        _notReadySince = null;
        return NotReadyLimit;
    }

    private void OnSessionEnded(Session session, int exitCode) {
        lock (_lock) {
            _session = null;
            _lastExitCode = exitCode;
            _log($"the indexer exited with code {exitCode} ({(session.IsStopRequested ? "as asked" : "unasked")})");
            if (!session.IsStopRequested) {
                CountUnaskedExit(exitCode);
            }
            Pulse();
        }
    }

    private void CountUnaskedExit(int exitCode) {
        _unaskedExits.RemoveAll(exit => _clock.GetElapsedTime(exit) > ExitWindow);
        _unaskedExits.Add(_clock.GetTimestamp());
        if (_unaskedExits.Count >= MaxExits) {
            Fail(
                $"the indexer exited {_unaskedExits.Count} times within {ExitWindow.TotalMinutes} minutes, "
                    + $"the last time with exit code {exitCode}; see {_logFile}"
            );
        }
    }

    private void Fail(string message) {
        _failure = new Failure(message, _clock.GetTimestamp());
        _log(message);
    }

    private void Pulse() {
        var changed = _changed;
        _changed = NewSignal();
        changed.SetResult();
    }

    // What the host does must not depend on whether a line can be written.
    private static Action<string> NeverThrowing(Action<string> log) {
        var hasFailed = 0;
        return message => {
            try {
                log(message);
            } catch (Exception ex) {
                if (Interlocked.Exchange(ref hasFailed, 1) == 0) {
                    Debug.WriteLine($"the log of the index host failed: {ex}");
                }
            }
        };
    }

    private static TaskCompletionSource NewSignal() {
        return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
