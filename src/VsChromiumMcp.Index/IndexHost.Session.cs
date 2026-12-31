using System.Text.Json;
using VsChromium.Protocol.Generated;

namespace VsChromiumMcp.Index;

public sealed partial class IndexHost {
    /// <summary>
    /// The life of one indexer process, from its first request to its exit. Members without a note of their own
    /// are used under the lock of the host.
    /// </summary>
    private sealed class Session : IMessageObserver {
        private static readonly TimeSpan[] CheckRetryDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)];

        private readonly record struct LoadCounts(int Loading, int Progress);

        private readonly IndexHost _host;
        private readonly IIndexChild _child;
        private readonly string[] _roots;
        private readonly IndexReadiness _readiness = new();
        private readonly TaskCompletionSource _stopSignal = NewSignal();
        private readonly TaskCompletionSource _killSignal = NewSignal();
        private long? _checkingVersion;
        private long? _checkedVersion;
        private int _failedChecks;
        private string? _missingRoot;
        private LoadCounts _atAdmission;
        private LoadCounts _atLastResponse;

        public Session(IndexHost host, IIndexChild child, string[] roots) {
            _host = host;
            _child = child;
            _roots = roots;
            Connection = new JsonRpcConnection(child.Output, child.Input, this, host._log);
        }

        /// <summary>Used without the lock.</summary>
        public JsonRpcConnection Connection { get; }

        /// <summary>The folders the process was started with. Used without the lock.</summary>
        public IReadOnlyList<string> Roots => _roots;

        /// <summary>Ends when the process has exited and the host knows. Used without the lock.</summary>
        public Task Ended { get; private set; } = Task.CompletedTask;

        public bool IsStopRequested { get; private set; }

        public string? NotReadyReason {
            get {
                if (IsStopRequested) {
                    return "the indexer is restarting";
                }
                if (!_readiness.IsReady) {
                    return _readiness.NotReadyReason;
                }
                if (_checkedVersion != _readiness.TreeVersion) {
                    return "checking the indexed folders";
                }
                return _missingRoot is null ? null : $"root {_missingRoot} is not indexed";
            }
        }

        /// <summary>What was read between the admission of the running unit and its last response.</summary>
        public Interruption InterruptionSinceAdmission =>
            _atLastResponse.Progress != _atAdmission.Progress ? Interruption.PartialIndex
            : _atLastResponse.Loading != _atAdmission.Loading ? Interruption.FilesChanged
            : Interruption.None;

        private LoadCounts CurrentCounts => new(_readiness.LoadingCount, _readiness.LoadingProgressCount);

        public void Start() {
            Connection.Start();
            Ended = Task.Run(SuperviseAsync);
            _ = Task.Run(InitializeAsync);
        }

        /// <summary>Lets a unit in when the index is ready.</summary>
        public bool TryAdmit() {
            if (NotReadyReason is not null) {
                return false;
            }
            _atAdmission = CurrentCounts;
            _atLastResponse = _atAdmission;
            return true;
        }

        /// <summary>Asks the process to exit. <see cref="Ended"/> says when it has.</summary>
        public void RequestStop(string reason) {
            if (IsStopRequested) {
                return;
            }
            IsStopRequested = true;
            _stopSignal.SetResult();
            _host._log($"stopping the indexer: {reason}");
        }

        /// <summary>Ends the process at once, also when it was already asked to exit.</summary>
        public void RequestKill(string reason) {
            _killSignal.TrySetResult();
            RequestStop(reason);
            _host._log($"killing the indexer: {reason}");
        }

        /// <summary>
        /// Lets no further unit in. A write can fail before the read loop sees the end of the stream, and a unit
        /// let in between the two would be blamed for a second crash.
        /// </summary>
        public void MarkConnectionLost() {
            _readiness.ConnectionLost();
        }

        void IMessageObserver.OnNotification(string method, JsonElement parameters) {
            lock (_host._lock) {
                Apply(method, parameters);
                OnReadinessChanged();
            }
        }

        void IMessageObserver.OnResponse(long id, string method) {
            lock (_host._lock) {
                // The host's own check can run beside a unit, and says nothing about when the unit read the index.
                if (method != ProtocolMethods.TreeGet) {
                    _atLastResponse = CurrentCounts;
                }
            }
        }

        void IMessageObserver.OnConnectionLost() {
            lock (_host._lock) {
                _readiness.ConnectionLost();
                OnReadinessChanged();
            }
        }

        private void Apply(string method, JsonElement parameters) {
            var context = ProtocolJsonContext.Default;
            switch (method) {
                case ProtocolMethods.IndexScanStarted:
                    _readiness.ScanStarted();
                    break;
                case ProtocolMethods.IndexScanFinished:
                    _readiness.ScanFinished(Required(parameters.Deserialize(context.ScanFinishedParams), method));
                    break;
                case ProtocolMethods.IndexLoading:
                    _readiness.Loading();
                    break;
                case ProtocolMethods.IndexLoadingProgress:
                    _readiness.LoadingProgress();
                    break;
                case ProtocolMethods.IndexLoaded:
                    ApplyLoaded(Required(parameters.Deserialize(context.FilesLoadedParams), method));
                    break;
                case ProtocolMethods.IndexStateChanged:
                    _readiness.StateChanged(Required(parameters.Deserialize(context.IndexStateChangedParams), method).Status);
                    break;
            }
        }

        private void ApplyLoaded(FilesLoadedParams load) {
            _readiness.Loaded(load);
            if (load.Error is null && load.FromCache != true) {
                _host._lastIndexUpdate = _host._clock.GetUtcNow();
            }
        }

        private static T Required<T>(T? parameters, string method)
            where T : class {
            return parameters ?? throw new InvalidDataException($"the parameters of {method} are null");
        }

        private void OnReadinessChanged() {
            CheckRootsWhenNeeded();
            SignalChange();
        }

        private void CheckRootsWhenNeeded() {
            var version = _readiness.TreeVersion;
            if (_readiness.IsReady && version != _checkedVersion && version != _checkingVersion && version is not null) {
                _checkingVersion = version;
                _ = Task.Run(() => CheckRootsAsync(version.Value));
            }
        }

        private void SignalChange() {
            if (NotReadyReason is null) {
                _host._notReadySince = null;
            }
            _host.Pulse();
        }

        // Runs without the lock, and never throws, as nothing awaits it.
        private async Task CheckRootsAsync(long version) {
            FileSystemTree? tree = null;
            Exception? failure = null;
            try {
                var context = ProtocolJsonContext.Default;
                tree = await Connection.SendAsync(
                    ProtocolMethods.TreeGet,
                    new TreeParams(),
                    context.TreeParams,
                    context.FileSystemTree,
                    CancellationToken.None
                );
            } catch (Exception ex) {
                failure = ex;
            }
            lock (_host._lock) {
                _checkingVersion = null;
                if (failure is not null) {
                    RepeatCheck();
                    _host._log($"asking the indexer for its folders failed: {failure.Message}");
                    return;
                }
                _failedChecks = 0;
                // Another version than the one loaded says nothing about the index; its own load is checked next.
                if (tree?.Version == version) {
                    _checkedVersion = version;
                    _missingRoot = _roots.FirstOrDefault(root => !tree.Projects.Exists(project => IsSameFolder(project.RootPath, root)));
                    if (_missingRoot is not null) {
                        _host._log($"root {_missingRoot} is not indexed");
                    }
                }
                SignalChange();
            }
        }

        // Besides, every notification repeats a check that is still needed.
        private void RepeatCheck() {
            _failedChecks++;
            if (_failedChecks == 1) {
                CheckRootsWhenNeeded();
            } else if (_failedChecks - 2 < CheckRetryDelays.Length) {
                _ = CheckRootsAfterAsync(Task.Delay(CheckRetryDelays[_failedChecks - 2], _host._clock));
            }
        }

        private async Task CheckRootsAfterAsync(Task delay) {
            await delay;
            lock (_host._lock) {
                CheckRootsWhenNeeded();
            }
        }

        private static bool IsSameFolder(string left, string right) {
            return string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);
        }

        private static string Normalize(string path) {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }

        // Runs without the lock, and never throws, as nothing awaits it.
        private async Task InitializeAsync() {
            try {
                var context = ProtocolJsonContext.Default;
                var server = await Connection.SendAsync(
                    ProtocolMethods.ServerInitialize,
                    new InitializeParams { ClientName = "VsChromiumMcp", ProtocolVersion = ProtocolVersion },
                    context.InitializeParams,
                    context.InitializeResult,
                    CancellationToken.None
                );
                if (server.ProtocolVersion != ProtocolVersion) {
                    Refuse($"the indexer speaks protocol version {server.ProtocolVersion}, but version {ProtocolVersion} is needed");
                    return;
                }
                foreach (var root in _roots) {
                    await RegisterAsync(root);
                }
            } catch (IndexConnectionLostException ex) {
                _host._log($"the indexer went away while it was being set up: {ex.Message}");
            } catch (Exception ex) {
                Refuse($"the indexer could not be set up: {ex.Message}");
            }
        }

        private async Task RegisterAsync(string root) {
            try {
                var parameters = new FilesRegisterParams { Path = root };
                var parametersType = ProtocolJsonContext.Default.FilesRegisterParams;
                await Connection.SendAsync(ProtocolMethods.FilesRegister, parameters, parametersType, CancellationToken.None);
            } catch (IndexRequestException ex) {
                _host._log($"registering {root} failed: {ex.Message}");
            }
        }

        private void Refuse(string message) {
            lock (_host._lock) {
                _host.Fail(message);
                RequestStop(message);
                _host.Pulse();
            }
        }

        private async Task SuperviseAsync() {
            await Task.WhenAny(Connection.Completion, _child.Exited, _stopSignal.Task);
            if (!_child.Exited.IsCompleted) {
                await EndChildAsync();
            }
            var exitCode = await _child.Exited;
            await Connection.Completion;
            Try("releasing the indexer", _child.Dispose);
            _host.OnSessionEnded(this, exitCode);
        }

        private async Task EndChildAsync() {
            if (!_killSignal.Task.IsCompleted) {
                using var grace = new CancellationTokenSource();
                var graceOver = Task.Delay(ExitGrace, _host._clock, grace.Token);
                // Never waited for, as closing the input blocks behind a write that is stuck.
                _ = Task.Run(() => Try("closing the input of the indexer", _child.CloseInput));
                await Task.WhenAny(_child.Exited, _killSignal.Task, graceOver);
                await grace.CancelAsync();
            }
            while (!_child.Exited.IsCompleted) {
                using var retry = new CancellationTokenSource();
                var retryDue = Task.Delay(KillRetryDelay, _host._clock, retry.Token);
                _host._log("the indexer has not exited; killing it");
                Try("killing the indexer", _child.Kill);
                await Task.WhenAny(_child.Exited, retryDue);
                await retry.CancelAsync();
            }
        }

        private void Try(string what, Action action) {
            try {
                action();
            } catch (Exception ex) {
                _host._log($"{what} failed: {ex.Message}");
            }
        }
    }
}
