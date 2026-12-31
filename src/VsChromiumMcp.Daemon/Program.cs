using System.Globalization;
using VsChromiumMcp.Index;
using VsChromiumMcp.Shared;

namespace VsChromiumMcp.Daemon;

internal static class Program {
    private const string ServerName = "VsChromium.Server.exe";

    public static async Task<int> Main() {
        Log.Init("daemon");
        using var instance = TryBecomeOnlyInstance();
        if (instance is null) {
            Log.Info("daemon: another instance is running; exiting");
            return 0;
        }
        using var shutdown = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => {
            e.Cancel = true;
            shutdown.Cancel();
        };
        await File.WriteAllTextAsync(Paths.DaemonPidFile, Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

        var serverPath = FindServer();
        var host = new IndexHost(() => ServerProcess.Start(serverPath, Paths.CacheDir, Log.Info), [], TimeProvider.System, Log.Info, Log.FilePath);
        var roots = new IndexedRoots(new RootRegistry(Paths.AppDataRoot), host, Log.FilePath);
        try {
            await new PipeServer(new RequestHandler(new SearchService(host, roots), roots), shutdown.Token).RunAsync();
        } finally {
            Log.Info("daemon: shutting down");
            await host.StopAsync();
            File.Delete(Paths.DaemonPidFile);
        }
        return 0;
    }

    // The mutex is never waited for or released: it exists as long as the process that created it.
    private static Mutex? TryBecomeOnlyInstance() {
        try {
            var mutex = new Mutex(initiallyOwned: false, Paths.MutexName, out var isNew);
            if (isNew) {
                return mutex;
            }
            mutex.Dispose();
        } catch (UnauthorizedAccessException ex) {
            Log.Info($"daemon: the mutex belongs to an instance with other rights: {ex.Message}");
        }
        return null;
    }

    private static string FindServer() {
        var installed = Path.Combine(AppContext.BaseDirectory, "server", ServerName);
        if (File.Exists(installed)) {
            return installed;
        }
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent) {
            if (File.Exists(Path.Combine(folder.FullName, "VsChromiumMcp.slnx"))) {
                return Path.Combine(folder.FullName, @"vendor-build\publish\win-x64", ServerName);
            }
        }
        return installed;
    }
}
