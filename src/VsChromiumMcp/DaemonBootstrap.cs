using System.Diagnostics;
using System.IO.Pipes;
using ModelContextProtocol;
using VsChromiumMcp.Shared;

namespace VsChromiumMcp;

/// <summary>Connects to the daemon, starting it when it is not running.</summary>
internal static class DaemonBootstrap {
    private const string DaemonName = "VsChromiumMcp.Daemon.exe";

    private static readonly TimeSpan RunningTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);

    /// <exception cref="McpException">The daemon could not be started or reached.</exception>
    public static async Task<NamedPipeClientStream> ConnectAsync(CancellationToken cancellationToken) {
        if (await TryConnectAsync(RunningTimeout, cancellationToken) is { } running) {
            return running;
        }
        // A second daemon exits by itself, so it does no harm to start one while another is slow to answer.
        Spawn(FindDaemon());
        return await TryConnectAsync(StartTimeout, cancellationToken)
            ?? throw new McpException(
                $"the daemon did not answer within {StartTimeout.TotalSeconds} s of its start; see the logs in {Paths.LogsDir}"
            );
    }

    private static async Task<NamedPipeClientStream?> TryConnectAsync(TimeSpan timeout, CancellationToken cancellationToken) {
        var pipe = new NamedPipeClientStream(".", Paths.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try {
            await pipe.ConnectAsync(timeout, cancellationToken);
            return pipe;
        } catch (TimeoutException) {
            await pipe.DisposeAsync();
            return null;
        } catch {
            await pipe.DisposeAsync();
            throw;
        }
    }

    // "cmd /c start" returns at once and leaves the daemon without a parent, so it outlives this process.
    private static void Spawn(string daemonPath) {
        var startInfo = new ProcessStartInfo("cmd.exe", $"/c start \"VsChromiumMcp.Daemon\" /b \"{daemonPath}\"") {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(daemonPath),
        };
        if (Paths.HomeOverride is { } home) {
            // Absolute, since the daemon runs in another working folder.
            startInfo.Environment[Paths.HomeVariable] = home;
        }
        try {
            using var process = Process.Start(startInfo);
        } catch (Exception ex) {
            throw new McpException($"the daemon {daemonPath} could not be started: {ex.Message}", ex);
        }
    }

    // Beside this program when installed, else the build output of the repository.
    private static string FindDaemon() {
        var installed = Path.Combine(AppContext.BaseDirectory, DaemonName);
        if (File.Exists(installed)) {
            return installed;
        }
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent) {
            if (File.Exists(Path.Combine(folder.FullName, "VsChromiumMcp.slnx"))) {
                string[] built = [.. new[] { "Release", "Debug" }.Select(configuration => BuiltDaemon(folder.FullName, configuration))];
                return built.FirstOrDefault(File.Exists) ?? throw new McpException($"{built[0]} does not exist; run scripts/build.ps1");
            }
        }
        throw new McpException($"{installed} does not exist; run scripts/install.ps1");
    }

    private static string BuiltDaemon(string repository, string configuration) {
        return Path.Combine(repository, @"src\VsChromiumMcp.Daemon\bin", configuration, "net10.0-windows", DaemonName);
    }
}
