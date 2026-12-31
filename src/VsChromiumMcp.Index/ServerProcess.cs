using System.Diagnostics;

namespace VsChromiumMcp.Index;

/// <summary>A VsChromium.Server.exe process speaking JSON-RPC over its standard input and output.</summary>
public sealed class ServerProcess : IIndexChild {
    private readonly Process _process;

    private ServerProcess(Process process) {
        _process = process;
        Exited = WaitForExitAsync();
    }

    public Stream Input => _process.StandardInput.BaseStream;

    public Stream Output => _process.StandardOutput.BaseStream;

    public Task<int> Exited { get; }

    /// <summary>Starts the server.</summary>
    /// <param name="serverPath">The full path of VsChromium.Server.exe.</param>
    /// <param name="cacheDirectory">The folder of the index cache, used by one running server at a time.</param>
    /// <param name="log">Receives each line the server writes to its standard error.</param>
    /// <exception cref="FileNotFoundException">The server is not there.</exception>
    public static ServerProcess Start(string serverPath, string cacheDirectory, Action<string> log) {
        if (!File.Exists(serverPath)) {
            throw new FileNotFoundException($"the indexer {serverPath} does not exist", serverPath);
        }
        var startInfo = new ProcessStartInfo(serverPath) {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(serverPath),
        };
        startInfo.ArgumentList.Add("--jsonrpc");
        startInfo.ArgumentList.Add("--cache-dir");
        startInfo.ArgumentList.Add(cacheDirectory);
        var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"{serverPath} did not start");
        var processId = process.Id;
        process.ErrorDataReceived += (_, line) => {
            if (line.Data is not null) {
                log($"[indexer {processId}] {line.Data}");
            }
        };
        log($"started indexer process {processId}");
        process.BeginErrorReadLine();
        return new ServerProcess(process);
    }

    public void CloseInput() {
        _process.StandardInput.Close();
    }

    public void Kill() {
        _process.Kill(entireProcessTree: true);
    }

    public void Dispose() {
        _process.StandardInput.Dispose();
        _process.StandardOutput.Dispose();
        _process.Dispose();
    }

    private async Task<int> WaitForExitAsync() {
        await _process.WaitForExitAsync();
        return _process.ExitCode;
    }
}
