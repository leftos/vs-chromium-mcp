using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace VsChromiumMcp.Index;

/// <summary>
/// A JSON-RPC 2.0 client over a pair of streams. One loop reads the messages, and for each one, in the
/// order read, calls the observer and then completes the request it answers.
/// </summary>
internal sealed class JsonRpcConnection {
    private sealed record PendingRequest(string Method, TaskCompletionSource<JsonElement> Response);

    private readonly Stream _input;
    private readonly Stream _output;
    private readonly IMessageObserver _observer;
    private readonly Action<string> _log;
    private readonly Lock _writeLock = new();
    private readonly Lock _pendingLock = new();
    private readonly Dictionary<long, PendingRequest> _pending = [];
    private bool _lost;
    private Exception? _failure;
    private long _lastId;

    /// <param name="input">The stream the messages of the server are read from.</param>
    /// <param name="output">The stream the requests are written to.</param>
    /// <param name="observer">Called on the read loop for each message.</param>
    /// <param name="log">Receives what went wrong when no caller can be told.</param>
    public JsonRpcConnection(Stream input, Stream output, IMessageObserver observer, Action<string> log) {
        _input = new BufferedStream(input, 64 * 1024);
        _output = output;
        _observer = observer;
        _log = log;
    }

    /// <summary>Ends when the read loop has ended and every waiting request has failed.</summary>
    public Task Completion { get; private set; } = Task.CompletedTask;

    /// <summary>Starts the read loop.</summary>
    public void Start() {
        Completion = Task.Run(ReadLoopAsync);
    }

    /// <summary>
    /// Sends a request and returns its result. Cancelling asks the server to end the request and still
    /// waits for its response, so the returned task ends only when the server is done with the request.
    /// </summary>
    /// <exception cref="IndexRequestException">The server answered with an error.</exception>
    /// <exception cref="IndexConnectionLostException">The connection ended before the response.</exception>
    /// <exception cref="OperationCanceledException">The server confirmed the cancellation.</exception>
    public async Task<TResult> SendAsync<TParams, TResult>(
        string method,
        TParams parameters,
        JsonTypeInfo<TParams> parametersType,
        JsonTypeInfo<TResult> resultType,
        CancellationToken cancellationToken
    ) {
        var result = await RequestAsync(method, parameters, parametersType, cancellationToken);
        return result.Deserialize(resultType) ?? throw new InvalidDataException($"the result of {method} is null");
    }

    /// <summary>Sends a request that has no result, and waits for its response.</summary>
    public Task SendAsync<TParams>(
        string method,
        TParams parameters,
        JsonTypeInfo<TParams> parametersType,
        CancellationToken cancellationToken
    ) {
        return RequestAsync(method, parameters, parametersType, cancellationToken);
    }

    private async Task<JsonElement> RequestAsync<TParams>(
        string method,
        TParams parameters,
        JsonTypeInfo<TParams> parametersType,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        var id = Interlocked.Increment(ref _lastId);
        var content = Serialize(
            method,
            writer => {
                writer.WriteNumber("id", id);
                writer.WritePropertyName("params");
                JsonSerializer.Serialize(writer, parameters, parametersType);
            }
        );
        var response = AddPending(id, method);
        try {
            Write(content);
        } catch (IndexConnectionLostException) {
            RemovePending(id);
            throw;
        }
        using var registration = cancellationToken.Register(() => CancelRequest(id));
        try {
            return await response;
        } catch (IndexRequestException ex) when (ex.Code == IndexRequestException.RequestCancelled && cancellationToken.IsCancellationRequested) {
            throw new OperationCanceledException(ex.Message, ex, cancellationToken);
        }
    }

    private Task<JsonElement> AddPending(long id, string method) {
        var request = new PendingRequest(method, new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (_pendingLock) {
            if (_lost) {
                throw ConnectionLost(method);
            }
            _pending.Add(id, request);
        }
        return request.Response.Task;
    }

    private void RemovePending(long id) {
        lock (_pendingLock) {
            _pending.Remove(id);
        }
    }

    private PendingRequest? FindPending(long id) {
        lock (_pendingLock) {
            return _pending.GetValueOrDefault(id);
        }
    }

    private void CancelRequest(long id) {
        if (FindPending(id) is null) {
            return;
        }
        var content = Serialize(
            "$/cancelRequest",
            writer => {
                writer.WriteStartObject("params");
                writer.WriteNumber("id", id);
                writer.WriteEndObject();
            }
        );
        try {
            Write(content);
        } catch (IndexConnectionLostException ex) {
            _log($"cancelling request {id} failed: {ex.InnerException?.Message}");
        }
    }

    private static byte[] Serialize(string method, Action<Utf8JsonWriter> writeRest) {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer)) {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", "2.0");
            writer.WriteString("method", method);
            writeRest(writer);
            writer.WriteEndObject();
        }
        return buffer.ToArray();
    }

    private void Write(byte[] content) {
        var message = MessageFraming.Frame(content);
        try {
            lock (_writeLock) {
                _output.Write(message);
                _output.Flush();
            }
        } catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) {
            throw new IndexConnectionLostException("writing to the indexer failed", ex);
        }
    }

    private async Task ReadLoopAsync() {
        try {
            while (await MessageFraming.ReadAsync(_input) is { } content) {
                Dispatch(content);
            }
        } catch (Exception ex) {
            _failure = ex;
            _log($"reading from the indexer failed: {ex.GetType().Name}: {ex.Message}");
        }
        try {
            _observer.OnConnectionLost();
        } finally {
            FailPending();
        }
    }

    private void Dispatch(byte[] content) {
        using var document = JsonDocument.Parse(content);
        var message = document.RootElement;
        if (message.TryGetProperty("method", out var method)) {
            var parameters = message.TryGetProperty("params", out var value) ? value : default;
            _observer.OnNotification(method.GetString() ?? "", parameters);
            return;
        }
        var id = message.TryGetProperty("id", out var idValue) && idValue.ValueKind == JsonValueKind.Number ? idValue.GetInt64() : 0;
        if (FindPending(id) is not { } request) {
            var error = message.TryGetProperty("error", out var value) ? value.GetRawText() : "no error";
            _log($"the indexer sent a response to no waiting request (id {id}): {error}");
            return;
        }
        var complete = PrepareCompletion(request, message);
        _observer.OnResponse(id, request.Method);
        RemovePending(id);
        complete();
    }

    // A malformed response throws here, while its request is still pending, so the request fails with the connection.
    private static Action PrepareCompletion(PendingRequest request, JsonElement message) {
        if (message.TryGetProperty("error", out var error)) {
            var text = error.GetProperty("message").GetString() ?? "";
            var exception = new IndexRequestException(error.GetProperty("code").GetInt32(), text);
            return () => request.Response.SetException(exception);
        }
        var result = message.GetProperty("result").Clone();
        return () => request.Response.SetResult(result);
    }

    private void FailPending() {
        PendingRequest[] requests;
        lock (_pendingLock) {
            _lost = true;
            requests = [.. _pending.Values];
            _pending.Clear();
        }
        foreach (var request in requests) {
            request.Response.SetException(ConnectionLost(request.Method));
        }
    }

    private IndexConnectionLostException ConnectionLost(string method) {
        return new IndexConnectionLostException($"the connection to the indexer ended before the response to {method}", _failure);
    }
}
