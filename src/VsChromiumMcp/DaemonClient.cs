using System.Text;
using System.Text.Json;
using ModelContextProtocol;
using VsChromiumMcp.Shared;

namespace VsChromiumMcp;

/// <summary>Calls the daemon, over a connection of its own for each call, so no answer can reach another call.</summary>
internal static class DaemonClient {
    /// <summary>Returns the text of the answer. Cancelling closes the connection, which ends the call in the daemon.</summary>
    /// <exception cref="McpException">The call failed. Only this type's message reaches the MCP client.</exception>
    public static async Task<string> CallAsync(string method, object? arguments, CancellationToken cancellationToken) {
        try {
            var element = arguments is null ? (JsonElement?)null : JsonSerializer.SerializeToElement(arguments, PipeJson.Options);
            var response = await ExchangeAsync(new PipeRequest(method, element), cancellationToken);
            return response.Text ?? throw new McpException(response.Error ?? "the daemon sent an empty answer");
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            throw new McpException($"talking to the daemon failed: {ex.Message}; see the logs in {Paths.LogsDir}", ex);
        }
    }

    private static async Task<PipeResponse> ExchangeAsync(PipeRequest request, CancellationToken cancellationToken) {
        await using var pipe = await DaemonBootstrap.ConnectAsync(cancellationToken);
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request, PipeJson.Options) + '\n'), cancellationToken);
        using var reader = new StreamReader(pipe, Encoding.UTF8, false, bufferSize: 64 * 1024, leaveOpen: true);
        var line = await reader.ReadLineAsync(cancellationToken) ?? throw new IOException("it closed the connection without an answer");
        return JsonSerializer.Deserialize<PipeResponse>(line, PipeJson.Options) ?? throw new JsonException("the answer is null");
    }
}
