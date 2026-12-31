using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using VsChromiumMcp.Shared;

namespace VsChromiumMcp.Daemon;

/// <summary>Serves clients over a named pipe: one request and one answer for each connection.</summary>
internal sealed class PipeServer(RequestHandler handler, CancellationToken shutdown) {
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>Accepts clients until the daemon shuts down.</summary>
    public async Task RunAsync() {
        Log.Info($"pipe-server: listening on \\\\.\\pipe\\{Paths.PipeName}");
        while (!shutdown.IsCancellationRequested) {
            NamedPipeServerStream? pipe = null;
            try {
                pipe = CreatePipe();
                await pipe.WaitForConnectionAsync(shutdown);
            } catch (Exception ex) {
                pipe?.Dispose();
                if (shutdown.IsCancellationRequested) {
                    break;
                }
                Log.Error(ex, "pipe-server: accepting a client failed");
                await Task.Delay(RetryDelay, CancellationToken.None);
                continue;
            }
            _ = Task.Run(() => ServeAsync(pipe), CancellationToken.None);
        }
    }

    // PipeOptions.CurrentUserOnly also compares elevation, so an elevated daemon would lock out the user's other sessions.
    private static NamedPipeServerStream CreatePipe() {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("the current user has no SID");
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(
            Paths.PipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 0,
            outBufferSize: 0,
            security
        );
    }

    // Never throws, as nothing awaits it.
    private async Task ServeAsync(NamedPipeServerStream pipe) {
        await using (pipe) {
            try {
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, bufferSize: 4096, leaveOpen: true);
                if (await reader.ReadLineAsync(shutdown) is not { } line) {
                    return;
                }
                if (await AnswerAsync(pipe, line) is not { } response) {
                    return;
                }
                await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(response, PipeJson.Options) + '\n'), shutdown);
                pipe.WaitForPipeDrain();
            } catch (Exception ex) {
                Log.Warn($"pipe-server: a client was lost: {ex.Message}");
            }
        }
    }

    // Returns null when the client went away, or the daemon shuts down, before the answer.
    private async Task<PipeResponse?> AnswerAsync(NamedPipeServerStream pipe, string line) {
        using var call = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        using var answered = new CancellationTokenSource();
        var watch = CancelWhenClosedAsync(pipe, call, answered.Token);
        try {
            return await handler.HandleAsync(line, call.Token);
        } catch (OperationCanceledException) {
            Log.Info("pipe-server: a call was cancelled");
            return null;
        } finally {
            await answered.CancelAsync();
            await watch;
        }
    }

    // A client sends nothing after its request, so the next thing to read is the end of the pipe.
    private static async Task CancelWhenClosedAsync(NamedPipeServerStream pipe, CancellationTokenSource call, CancellationToken answered) {
        var buffer = new byte[256];
        while (true) {
            var read = pipe.ReadAsync(buffer, answered).AsTask();
            await ((Task)read).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (read.IsCanceled) {
                return;
            }
            if (read.IsFaulted) {
                Log.Info($"pipe-server: reading from a client failed: {read.Exception.InnerException?.Message}");
            }
            if (read.IsFaulted || await read == 0) {
                await call.CancelAsync();
                return;
            }
        }
    }
}
