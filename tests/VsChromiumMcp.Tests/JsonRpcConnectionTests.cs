using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using VsChromium.Protocol.Generated;
using VsChromiumMcp.Index;

namespace VsChromiumMcp.Tests;

public class JsonRpcConnectionTests {
    private const string Notification = """{"jsonrpc":"2.0","method":"index/loading","params":{"operationId":1}}""";
    private const string Response = """{"jsonrpc":"2.0","id":1,"result":{"version":4,"projects":[]}}""";

    private readonly ChunkStream _fromServer = new();
    private readonly ChunkStream _toServer = new();
    private readonly RecordingObserver _observer = new();
    private readonly JsonRpcConnection _connection;

    public JsonRpcConnectionTests() {
        _connection = new JsonRpcConnection(_fromServer, _toServer, _observer, _ => { });
        _connection.Start();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadLoop_ResponseAndNotification_ReachObserverInOrderSent(bool responseFirst) {
        var request = SendTreeGetAsync(CancellationToken.None);

        byte[] response = Frame(Response);
        byte[] notification = Frame(Notification);
        _fromServer.Write(responseFirst ? [.. response, .. notification] : [.. notification, .. response]);

        Assert.Equal(4, (await Hang.Guarded(request, "the response")).Version);
        await Hang.Guarded(_fromServer.WaitDrainedAsync(), "both messages to be read");
        string[] expected = responseFirst ? ["response 1", "index/loading"] : ["index/loading", "response 1"];
        Assert.Equal(expected, _observer.Seen.Select(seen => seen.What));
    }

    [Fact]
    public async Task SendAsync_Cancelled_SendsCancelRequestAndEndsAtItsResponse() {
        using var cancellation = new CancellationTokenSource();
        var request = SendTreeGetAsync(cancellation.Token);
        await ReadRequestAsync();

        await cancellation.CancelAsync();

        var cancel = await ReadRequestAsync();
        Assert.Equal("$/cancelRequest", cancel.GetProperty("method").GetString());
        Assert.Equal(1, cancel.GetProperty("params").GetProperty("id").GetInt64());
        Assert.False(request.IsCompleted);
        _fromServer.Write(Frame("""{"jsonrpc":"2.0","id":1,"error":{"code":-32800,"message":"Request cancelled"}}"""));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Hang.Guarded(request, "the cancelled request"));
        Assert.Equal(["response 1"], _observer.Seen.Select(seen => seen.What));
    }

    [Fact]
    public async Task SendAsync_ErrorResponse_KeepsCodeAndMessage() {
        var request = SendTreeGetAsync(CancellationToken.None);

        _fromServer.Write(Frame("""{"jsonrpc":"2.0","id":1,"error":{"code":-32001,"message":"Text is too short"}}"""));

        var error = await Assert.ThrowsAsync<IndexRequestException>(() => Hang.Guarded(request, "the error response"));
        Assert.Equal(-32001, error.Code);
        Assert.Equal("Text is too short", error.Message);
    }

    [Fact]
    public async Task ReadLoop_StreamEnds_FailsEveryWaitingRequest() {
        var first = SendTreeGetAsync(CancellationToken.None);
        var second = SendTreeGetAsync(CancellationToken.None);

        _fromServer.Complete();

        await Assert.ThrowsAsync<IndexConnectionLostException>(() => Hang.Guarded(first, "the first request to fail"));
        await Assert.ThrowsAsync<IndexConnectionLostException>(() => Hang.Guarded(second, "the second request to fail"));
        Assert.Equal(["connection lost"], _observer.Seen.Select(seen => seen.What));
    }

    [Fact]
    public async Task ReadLoop_MessageSplitAcrossReadsWithNonAsciiBody_IsReadRight() {
        const string text = "Zürich – 日本";
        var message = Frame($$$"""{"jsonrpc":"2.0","method":"index/progress","params":{"displayText":"{{{text}}}"}}""");
        var insideCharacter = Array.IndexOf(message, (byte)0xC3) + 1;

        _fromServer.Write(message.AsSpan(0, 5));
        await Hang.Guarded(_fromServer.WaitDrainedAsync(), "the first part to be read");
        _fromServer.Write(message.AsSpan(5, insideCharacter - 5));
        await Hang.Guarded(_fromServer.WaitDrainedAsync(), "the second part to be read");
        _fromServer.Write(message.AsSpan(insideCharacter));
        await Hang.Guarded(_fromServer.WaitDrainedAsync(), "the last part to be read");

        var seen = Assert.Single(_observer.Seen);
        Assert.Equal("index/progress", seen.What);
        Assert.Equal(text, JsonSerializer.Deserialize(seen.Parameters, ProtocolJsonContext.Default.ProgressParams)?.DisplayText);
    }

    private Task<FileSystemTree> SendTreeGetAsync(CancellationToken cancellationToken) {
        return _connection.SendAsync(
            ProtocolMethods.TreeGet,
            new TreeParams(),
            ProtocolJsonContext.Default.TreeParams,
            ProtocolJsonContext.Default.FileSystemTree,
            cancellationToken
        );
    }

    private async Task<JsonElement> ReadRequestAsync() {
        var content = await Hang.Guarded(MessageFraming.ReadAsync(_toServer), "a message to the server");
        Assert.NotNull(content);
        return JsonElement.Parse(content);
    }

    private static byte[] Frame(string json) {
        return MessageFraming.Frame(Encoding.UTF8.GetBytes(json));
    }

    private sealed class RecordingObserver : IMessageObserver {
        public ConcurrentQueue<(string What, string Parameters)> Seen { get; } = new();

        public void OnNotification(string method, JsonElement parameters) {
            Seen.Enqueue((method, parameters.GetRawText()));
        }

        public void OnResponse(long id, string method) {
            Seen.Enqueue(($"response {id}", ""));
        }

        public void OnConnectionLost() {
            Seen.Enqueue(("connection lost", ""));
        }
    }
}
