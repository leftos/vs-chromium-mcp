extern alias server;

using System.Threading.Channels;
using server::VsChromium.Core.Files;
using server::VsChromium.Server;
using server::VsChromium.Server.FileSystem;
using server::VsChromium.Server.Search;
using server::VsChromium.Server.Threads;

namespace VsChromiumMcp.Tests;

/// <summary>
/// The patched part of the server, in this process: changes that arrive while others wait behind a long task. The
/// watcher and the time the queue is busy are in the hands of the test; everything else is the server's own.
/// </summary>
public sealed class LostChangesTests : IAsyncLifetime {
    private readonly TestTree _tree = new();
    private readonly ServerComponents _components = new();
    private readonly ManualWatcher _watcher = new();
    private readonly ParkingQueue _queue;
    private readonly FileSystemSnapshotManager _manager;
    private readonly SearchEngine _engine;
    private readonly string _root;

    public LostChangesTests() {
        _root = _tree.AddProject("root");
        _queue = new ParkingQueue(_components.LongRunningFileSystemTaskQueue);
        _manager = new FileSystemSnapshotManager(
            _components.FileSystemNameFactory,
            _components.FileSystem,
            _components.FileRegistrationTracker,
            _components.FileSystemSnapshotBuilder,
            _components.OperationProcessor,
            _components.ProjectDiscovery,
            _watcher,
            _components.TaskQueueFactory,
            _queue
        );
        _engine = new SearchEngine(
            _manager,
            _components.FileSystemNameFactory,
            _queue,
            _components.FileDatabaseSnapshotFactory,
            _components.ProjectDiscovery,
            _components.CompiledTextSearchDataFactory,
            _components.OperationProcessor,
            _components.IndexingWorkerPool
        );
    }

    public async ValueTask InitializeAsync() {
        _tree.AddFile(@"root\first.txt", "old text\n");
        _tree.AddFile(@"root\second.txt", "old text\n");
        _tree.AddFile(@"root\folder\before.txt", "old text\n");
        await RegisterAsync(_root);
        await _queue.WaitIdleAsync();
        Assert.Equal(["before.txt", "first.txt", "second.txt"], FilesWithText("old text"));
    }

    public ValueTask DisposeAsync() {
        _engine.Dispose();
        _components.Dispose();
        _tree.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task EditedFiles_TwoBatchesWait_BothAreRead() {
        using (await _queue.ParkAsync()) {
            await EditAsync("first.txt", "new text");
            await EditAsync("second.txt", "new text");
        }
        await _queue.WaitIdleAsync();

        Assert.Equal(["first.txt", "second.txt"], FilesWithText("new text"));
    }

    [Fact]
    public async Task CreatedFiles_TwoBatchesWait_BothAreFound() {
        using (await _queue.ParkAsync()) {
            await CreateAsync("third.txt", "new text");
            await CreateAsync("fourth.txt", "new text");
        }
        await _queue.WaitIdleAsync();

        Assert.Equal(["fourth.txt", "third.txt"], FilesWithText("new text"));
        Assert.Equal(["third.txt"], FilesNamed("third.txt"));
    }

    [Fact]
    public async Task FileOfANewFolder_DeletedWhileItsCreationWaits_IsNotFound() {
        // The scan of the folder finds the file before the change that names the file itself arrives.
        _tree.AddFile(@"root\added\gone.txt", "new text\n");
        await ReportAsync(ParkingQueue.PathsChanged, "added", PathChangeKind.Created, PathKind.Directory);
        await _queue.WaitIdleAsync();
        Assert.Equal(["gone.txt"], FilesWithText("new text"));

        using (await _queue.ParkAsync()) {
            await ReportAsync(ParkingQueue.PathsChanged, @"added\gone.txt", PathChangeKind.Created, PathKind.File);
            File.Delete(_tree.PathOf(@"root\added\gone.txt"));
            await ReportAsync(ParkingQueue.PathsChanged, @"added\gone.txt", PathChangeKind.Deleted, PathKind.File);
        }
        await _queue.WaitIdleAsync();

        Assert.Empty(FilesWithText("new text"));
        Assert.Empty(FilesNamed("gone.txt"));
    }

    [Fact]
    public async Task Folder_ReplacedByAnotherWhileTheChangesWait_HasTheNewFiles() {
        _tree.AddFile(@"other\after.txt", "new text\n");
        using (await _queue.ParkAsync()) {
            Directory.Move(_tree.PathOf(@"root\folder"), _tree.PathOf("away"));
            await ReportAsync(ParkingQueue.PathsChanged, "folder", PathChangeKind.Deleted, PathKind.Directory);
            Directory.Move(_tree.PathOf("other"), _tree.PathOf(@"root\folder"));
            await ReportAsync(ParkingQueue.PathsChanged, "folder", PathChangeKind.Created, PathKind.Directory);
        }
        await _queue.WaitIdleAsync();

        Assert.Equal(["after.txt"], FilesWithText("new text"));
        Assert.Empty(FilesNamed("before.txt"));
    }

    [Fact]
    public async Task WaitingChanges_TasksCancelledForANewProject_AreStillApplied() {
        var other = _tree.AddProject("otherRoot");
        using (await _queue.ParkAsync()) {
            await EditAsync("first.txt", "new text");
            await CreateAsync("third.txt", "new text");
            await RegisterAsync(other);
        }
        await _queue.WaitIdleAsync();

        Assert.Equal(["first.txt", "third.txt"], FilesWithText("new text"));
    }

    private async Task RegisterAsync(string root) {
        _components.FileRegistrationTracker.RegisterFileAsync(new FullPath(root));
        await _queue.WaitForTaskAsync(ParkingQueue.ProjectListChanged);
    }

    private Task EditAsync(string name, string text) {
        _tree.AddFile($@"root\{name}", text + "\n");
        return ReportAsync(ParkingQueue.FilesEdited, name, PathChangeKind.Changed, PathKind.File);
    }

    private Task CreateAsync(string name, string text) {
        _tree.AddFile($@"root\{name}", text + "\n");
        return ReportAsync(ParkingQueue.PathsChanged, name, PathChangeKind.Created, PathKind.File);
    }

    // Returns when the task of the change is in the queue, so the next change comes in a batch of its own.
    private Task ReportAsync(string task, string relativePath, PathChangeKind change, PathKind kind) {
        _watcher.Report(new PathChangeEntry(new FullPath(_root), new RelativePath(relativePath), change, kind));
        return _queue.WaitForTaskAsync(task);
    }

    private IEnumerable<string> FilesWithText(string text) {
        var result = _engine.SearchCode(new SearchParams { SearchString = text, MaxResults = 100 }, CancellationToken.None);
        return result.Entries.Select(entry => entry.FileName.Name).Order(StringComparer.Ordinal);
    }

    private IEnumerable<string> FilesNamed(string name) {
        var result = _engine.SearchFilePaths(new SearchParams { SearchString = name, MaxResults = 100 }, CancellationToken.None);
        return result.FileNames.Select(file => file.Name);
    }

    /// <summary>The server's queue, with a view on what is put into it and a way to keep it busy.</summary>
    private sealed class ParkingQueue(ITaskQueue queue) : ILongRunningFileSystemTaskQueue {
        public const string FilesEdited = "UpdateFileContentsTaskId";
        public const string PathsChanged = "FilesChangedTaskId";
        public const string ProjectListChanged = "ProjectListChangedTaskId";

        private readonly Channel<string> _enqueued = Channel.CreateUnbounded<string>();
        private int _count;

        public void Enqueue(TaskId id, Action<CancellationToken> task) {
            Enqueue(id, task, TimeSpan.Zero);
        }

        public void Enqueue(TaskId id, Action<CancellationToken> task, TimeSpan delay) {
            Interlocked.Increment(ref _count);
            queue.Enqueue(id, task, delay);
            _enqueued.Writer.TryWrite(id.Description);
        }

        public void CancelAll() {
            queue.CancelAll();
        }

        public Task WaitForTaskAsync(string description) {
            return Hang.Guarded(FindAsync(), $"the task {description}");

            async Task FindAsync() {
                while (await _enqueued.Reader.ReadAsync(TestContext.Current.CancellationToken) != description) { }
            }
        }

        /// <summary>Keeps the queue busy until the result is disposed.</summary>
        public async Task<IDisposable> ParkAsync() {
            var parked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new Release();
            queue.Enqueue(
                new TaskId("parked"),
                _ => {
                    parked.SetResult();
                    release.Wait();
                }
            );
            await Hang.Guarded(parked.Task, "the queue to be parked");
            return release;
        }

        /// <summary>Waits until every task has run, also those that the tasks themselves put into the queue.</summary>
        public async Task WaitIdleAsync() {
            int before;
            do {
                before = Volatile.Read(ref _count);
                var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                queue.Enqueue(new TaskId("probe"), _ => reached.SetResult());
                await Hang.Guarded(reached.Task, "the queue to be idle");
            } while (Volatile.Read(ref _count) != before);
        }

        private sealed class Release : IDisposable {
            private readonly ManualResetEventSlim _released = new();

            public void Wait() {
                _released.Wait();
            }

            public void Dispose() {
                _released.Set();
            }
        }
    }

    private sealed class ManualWatcher : IDirectoryChangeWatcherFactory, IDirectoryChangeWatcher {
        public event Action<IList<PathChangeEntry>>? PathsChanged;

        event Action<Exception> IDirectoryChangeWatcher.Error { add { } remove { } }

        event Action IDirectoryChangeWatcher.Paused { add { } remove { } }

        event Action IDirectoryChangeWatcher.Resumed { add { } remove { } }

        event Action IDirectoryChangeWatcher.RescanRequired { add { } remove { } }

        public void Report(PathChangeEntry change) {
            PathsChanged?.Invoke([change]);
        }

        public IDirectoryChangeWatcher CreateWatcher(TimeSpan? autoRestartDelay) {
            return this;
        }

        public void WatchDirectories(IEnumerable<FullPath> directories) { }

        public void Pause() { }

        public void Resume() { }
    }
}
