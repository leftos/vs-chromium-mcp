using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using VsChromium.Protocol.Generated;
using VsChromiumMcp.Index;

namespace VsChromiumMcp.Tests;

/// <summary>
/// An indexer driven by the test. It answers the requests of the host's own set-up by itself, and hands the
/// others to the test. What happens to it goes into the journal, in order.
/// </summary>
internal sealed class FakeChild : IIndexChild {
    private readonly ChunkStream _input = new();
    private readonly ChunkStream _output = new();
    private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _inputClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Channel<FakeRequest> _requests = Channel.CreateUnbounded<FakeRequest>();
    private readonly ConcurrentQueue<string> _journal;
    private readonly string _name;
    private readonly ManualResetEventSlim _hasExited = new();
    private volatile FileSystemTree _tree = new();
    private int _treeGetFailures;
    private int _killFailures;

    public FakeChild(string name, ConcurrentQueue<string> journal) {
        _name = name;
        _journal = journal;
        _journal.Enqueue($"{name} started");
        _ = Task.Run(ReadRequestsAsync);
    }

    public Stream Input => _input;

    public Stream Output => _output;

    public Task<int> Exited => _exited.Task;

    public Task InputClosed => _inputClosed.Task;

    public int ProtocolVersion { get; init; } = 1;

    public bool ExitsWhenInputCloses { get; init; } = true;

    /// <summary>True when closing the input returns only after the exit, as it does behind a stuck write.</summary>
    public bool BlocksWhenInputCloses { get; init; }

    /// <summary>How many of the next requests for the tree are answered with an error.</summary>
    public int TreeGetFailures {
        init => _treeGetFailures = value;
    }

    /// <summary>How many of the next attempts to kill the process fail.</summary>
    public int KillFailures {
        init => _killFailures = value;
    }

    public void CloseInput() {
        _input.Complete();
        _inputClosed.TrySetResult();
        if (BlocksWhenInputCloses) {
            _hasExited.Wait();
        } else if (ExitsWhenInputCloses) {
            Exit(0);
        }
    }

    public void Kill() {
        if (Interlocked.Decrement(ref _killFailures) >= 0) {
            throw new InvalidOperationException("the process cannot be killed now");
        }
        Exit(-1);
    }

    // The host releases the process once it has seen the exit, so the journal says when the host knew of it.
    public void Dispose() {
        if (_exited.Task.IsCompleted) {
            _journal.Enqueue($"{_name} exited");
        }
    }

    public void Exit(int code) {
        CloseOutput();
        _exited.TrySetResult(code);
        _hasExited.Set();
    }

    /// <summary>Ends the output while the process runs on.</summary>
    public void CloseOutput() {
        _output.Complete();
    }

    public Task<FakeRequest> NextRequestAsync() {
        return Hang.Guarded(_requests.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask(), $"a request to {_name}");
    }

    public void Respond<T>(FakeRequest request, T result) {
        _journal.Enqueue($"{_name} answered {request.Method}");
        var response = JsonSerializer.SerializeToNode(result, ProtocolJsonContext.Default.Options);
        Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = request.Id, ["result"] = response });
    }

    public void RespondCancelled(FakeRequest request) {
        RespondError(request, IndexRequestException.RequestCancelled, "Request cancelled");
    }

    public void RespondError(FakeRequest request, int code, string message) {
        _journal.Enqueue($"{_name} answered {request.Method}");
        var error = new JsonObject { ["code"] = code, ["message"] = message };
        Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = request.Id, ["error"] = error });
    }

    public void Notify(string method, int version = 0) {
        var parameters = new JsonObject { ["operationId"] = 1, ["oldVersion"] = 0, ["newVersion"] = version, ["treeVersion"] = version };
        Send(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters });
    }

    /// <summary>Scans and loads a tree with the given folders.</summary>
    public void LoadTree(int version, params string[] roots) {
        _tree = new FileSystemTree { Version = version, Projects = [.. roots.Select(root => new ProjectEntry { RootPath = root })] };
        Notify(ProtocolMethods.IndexScanStarted);
        Notify(ProtocolMethods.IndexScanFinished, version);
        Notify(ProtocolMethods.IndexLoading);
        Notify(ProtocolMethods.IndexLoaded, version);
    }

    /// <summary>Ends when the host has handled everything sent so far.</summary>
    public Task WaitHandledAsync() {
        return Hang.Guarded(_output.WaitDrainedAsync(), $"the host to read from {_name}");
    }

    private void Send(JsonObject message) {
        _output.Write(MessageFraming.Frame(JsonSerializer.SerializeToUtf8Bytes(message)));
    }

    private async Task ReadRequestsAsync() {
        while (await MessageFraming.ReadAsync(_input) is { } content) {
            var message = JsonElement.Parse(content);
            var method = message.GetProperty("method").GetString() ?? "";
            var id = message.TryGetProperty("id", out var value) ? value.GetInt64() : 0;
            var request = new FakeRequest(id, method, message.TryGetProperty("params", out var parameters) ? parameters : default);
            _journal.Enqueue($"{_name} got {method}");
            switch (method) {
                case ProtocolMethods.ServerInitialize:
                    Respond(request, new InitializeResult { ProtocolVersion = ProtocolVersion });
                    break;
                case ProtocolMethods.FilesRegister:
                    Respond<FileSystemTree?>(request, null);
                    break;
                case ProtocolMethods.TreeGet when Interlocked.Decrement(ref _treeGetFailures) >= 0:
                    RespondError(request, -32603, "no tree now");
                    break;
                case ProtocolMethods.TreeGet:
                    Respond(request, _tree);
                    break;
                default:
                    _requests.Writer.TryWrite(request);
                    break;
            }
        }
    }
}

internal sealed record FakeRequest(long Id, string Method, JsonElement Parameters);
