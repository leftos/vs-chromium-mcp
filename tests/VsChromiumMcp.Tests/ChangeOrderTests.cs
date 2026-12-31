extern alias server;

using server::VsChromium.Core.Files;
using server::VsChromium.Core.Memory;
using server::VsChromium.Core.Threads;
using server::VsChromium.Server;

namespace VsChromiumMcp.Tests;

/// <summary>
/// The patched part of the server that merges the changes of one path. The server's own watcher runs over file system
/// watchers and a clock in the hands of the test.
/// </summary>
public sealed class ChangeOrderTests : IDisposable {
    private const string Path = "path";
    private const string First = "first";
    private const string Last = "last";

    private readonly TestTree _tree = new();
    private readonly ServerComponents _components = new();

    public void Dispose() {
        _components.Dispose();
        _tree.Dispose();
    }

    [Theory]
    [InlineData(PathChangeKind.Created, PathKind.File, PathChangeKind.Changed, PathChangeKind.Created)]
    [InlineData(PathChangeKind.Created, PathKind.Directory, PathChangeKind.Changed, PathChangeKind.Created)]
    [InlineData(PathChangeKind.Created, PathKind.File, PathChangeKind.Created, PathChangeKind.Changed)]
    [InlineData(PathChangeKind.Created, PathKind.File, PathChangeKind.Deleted, PathChangeKind.Created)]
    [InlineData(PathChangeKind.Created, PathKind.Directory, PathChangeKind.Deleted, PathChangeKind.Created)]
    [InlineData(PathChangeKind.Created, PathKind.File, PathChangeKind.Deleted, PathChangeKind.Changed, PathChangeKind.Created)]
    [InlineData(PathChangeKind.Deleted, PathKind.File, PathChangeKind.Changed, PathChangeKind.Deleted)]
    public async Task ChangesOfOnePath_AreDeliveredAsOne(PathChangeKind expected, PathKind kind, params PathChangeKind[] changes) {
        var delivered = Assert.Single(await DeliverAsync(kind, changes));

        Assert.Equal((Path, expected, kind), (delivered.RelativePath.Value, delivered.ChangeKind, delivered.PathKind));
    }

    [Fact]
    public async Task CreatedThenDeleted_DeliversNothing() {
        Assert.Empty(await DeliverAsync(PathKind.File, PathChangeKind.Created, PathChangeKind.Deleted));
    }

    // The watcher delivers on the thread that also reads the changes, so those raised during a delivery are read together.
    private async Task<List<PathChangeEntry>> DeliverAsync(PathKind kind, params PathChangeKind[] changes) {
        var files = new FakeFileSystem(_components.FileSystem);
        var watcher = new DirectoryChangeWatcher(files, new RunningClock(), autoRestartDelay: null);
        List<PathChangeEntry> delivered = [];
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.PathsChanged += entries => {
            if (entries.Any(entry => entry.RelativePath.Value == First)) {
                foreach (var change in changes) {
                    files.Raise(Path, change, kind);
                }
                files.Raise(Last, PathChangeKind.Created, PathKind.File);
                return;
            }
            delivered.AddRange(entries.Where(entry => entry.RelativePath.Value != Last));
            if (entries.Any(entry => entry.RelativePath.Value == Last)) {
                done.TrySetResult();
            }
        };
        watcher.WatchDirectories([new FullPath(_tree.Folder)]);
        files.Raise(First, PathChangeKind.Created, PathKind.File);

        await Hang.Guarded(done.Task, "the changes to be delivered");
        return delivered;
    }

    /// <summary>A clock that moves on with every look at it, so that no delay has to be waited for.</summary>
    private sealed class RunningClock : IDateTimeProvider {
        private long _ticks = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

        public DateTime UtcNow => new(Interlocked.Add(ref _ticks, TimeSpan.TicksPerSecond * 2), DateTimeKind.Utc);
    }

    private sealed class FakeFileSystem(IFileSystem files) : IFileSystem {
        private readonly List<FakeWatcher> _watchers = [];

        /// <summary>Reports a change as Windows does: a write without the kind of its path, the others with it.</summary>
        public void Raise(string name, PathChangeKind change, PathKind kind) {
            var filter =
                change == PathChangeKind.Changed ? NotifyFilters.LastWrite
                : kind == PathKind.Directory ? NotifyFilters.DirectoryName
                : NotifyFilters.FileName;
            _watchers.Single(watcher => watcher.NotifyFilter == filter).Raise(name, change);
        }

        public IFileSystemWatcher CreateDirectoryWatcher(FullPath path) {
            var watcher = new FakeWatcher(path);
            _watchers.Add(watcher);
            return watcher;
        }

        public IFileInfoSnapshot GetFileInfoSnapshot(FullPath path) {
            return files.GetFileInfoSnapshot(path);
        }

        public string ReadText(FullPath path) {
            return files.ReadText(path);
        }

        public SafeNativeMemoryHandle ReadFileNulTerminated(FullPath path, long fileSize, int trailingByteCount) {
            return files.ReadFileNulTerminated(path, fileSize, trailingByteCount);
        }

        public IList<DirectoryEntry> GetDirectoryEntries(FullPath path) {
            return files.GetDirectoryEntries(path);
        }
    }

    private sealed class FakeWatcher(FullPath path) : IFileSystemWatcher {
        public event FileSystemEventHandler? Changed;

        public event FileSystemEventHandler? Created;

        public event FileSystemEventHandler? Deleted;

        event RenamedEventHandler IFileSystemWatcher.Renamed { add { } remove { } }

        event ErrorEventHandler IFileSystemWatcher.Error { add { } remove { } }

        public FullPath Path => path;

        public NotifyFilters NotifyFilter { get; set; }

        public int InternalBufferSize { get; set; }

        public bool IncludeSubdirectories { get; set; }

        public void Raise(string name, PathChangeKind change) {
            var (handler, type) = change switch {
                PathChangeKind.Changed => (Changed, WatcherChangeTypes.Changed),
                PathChangeKind.Created => (Created, WatcherChangeTypes.Created),
                PathChangeKind.Deleted => (Deleted, WatcherChangeTypes.Deleted),
                _ => throw new ArgumentOutOfRangeException(nameof(change)),
            };
            handler?.Invoke(this, new FileSystemEventArgs(type, path.Value, name));
        }

        public void Start() { }

        public void Stop() { }

        public void Dispose() { }
    }
}
