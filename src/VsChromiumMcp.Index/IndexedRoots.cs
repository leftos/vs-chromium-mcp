using System.Globalization;

namespace VsChromiumMcp.Index;

/// <summary>Keeps the folders of the indexer the same as the registered ones, and reports on both.</summary>
public sealed class IndexedRoots {
    private readonly RootRegistry _registry;
    private readonly IndexHost _host;
    private readonly string _logFile;
    private readonly SemaphoreSlim _applying = new(1, 1);
    private IReadOnlyList<string> _applied = [];

    /// <param name="registry">The registered folders.</param>
    /// <param name="host">The indexer, created with no folders.</param>
    /// <param name="logFile">The log file named in the status.</param>
    public IndexedRoots(RootRegistry registry, IndexHost host, string logFile) {
        _registry = registry;
        _host = host;
        _logFile = logFile;
    }

    /// <summary>
    /// Restarts the indexer when the folders that can be indexed are not the ones it was started with. Returns those folders.
    /// </summary>
    internal async Task<IReadOnlyList<string>> ApplyAsync(CancellationToken cancellationToken) {
        await _applying.WaitAsync(cancellationToken);
        try {
            var present = _registry.Present();
            if (!present.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(_applied)) {
                _applied = present;
                await _host.RestartAsync(present);
            }
            return present;
        } finally {
            _applying.Release();
        }
    }

    /// <summary>Registers the root of a path and waits for its index. The answer says whether the index is ready.</summary>
    /// <exception cref="IndexUnavailableException">The path cannot be indexed, or the indexer failed.</exception>
    public async Task<string> EnsureIndexedAsync(string path, CancellationToken cancellationToken) {
        var root = _registry.Register(SearchScope.AbsolutePath(path));
        await ApplyAsync(cancellationToken);
        try {
            await _host.RunUnitAsync(_ => Task.FromResult(true), cancellationToken);
        } catch (IndexUnavailableException ex) when (_host.Status.State != IndexProcessState.Failed) {
            return $"{root} is registered, but its index is not ready yet. {ex.Message}";
        }
        return $"{root} is indexed and ready to search.";
    }

    /// <summary>Unregisters a root. Its files stay as they are.</summary>
    /// <exception cref="IndexUnavailableException">The path is not a registered root.</exception>
    public async Task<string> RemoveIndexedAsync(string path, CancellationToken cancellationToken) {
        var root = _registry.Unregister(path);
        await ApplyAsync(cancellationToken);
        return $"{root} is no longer indexed.";
    }

    /// <summary>Describes the indexer and the registered folders.</summary>
    public string DescribeStatus() {
        var status = _host.Status;
        var updated = status.LastIndexUpdateUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        string[] lines =
        [
            $"Indexer: {DescribeState(status.State)}",
            $"Index: {(status.NotReadyReason is null ? "ready" : $"not ready ({status.NotReadyReason})")}",
            $"Last index update: {updated ?? "none yet"}",
            $"Last exit code: {status.LastExitCode?.ToString(CultureInfo.InvariantCulture) ?? "none"}",
            .. DescribeRoots(),
            $"Log file: {_logFile}",
        ];
        return string.Join('\n', lines);
    }

    private static string DescribeState(IndexProcessState state) {
        return state switch {
            IndexProcessState.Stopped => "stopped; the next search starts it",
            IndexProcessState.Running => "running",
            _ => "failed",
        };
    }

    // The status is what a user reads to find out what is wrong, so a broken list is shown in it.
    private IEnumerable<string> DescribeRoots() {
        try {
            var roots = _registry.All();
            return roots.Count == 0 ? ["Roots: none"] : roots.Select(root => $"Root: {root.Path} ({(root.IsMissing ? "missing" : "indexed")})");
        } catch (IndexUnavailableException ex) {
            return [$"Roots: {ex.Message}"];
        }
    }
}
