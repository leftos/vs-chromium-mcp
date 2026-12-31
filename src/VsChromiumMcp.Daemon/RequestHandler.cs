using System.Text.Json;
using VsChromiumMcp.Index;
using VsChromiumMcp.Shared;

namespace VsChromiumMcp.Daemon;

/// <summary>Answers a request of a client.</summary>
internal sealed class RequestHandler(SearchService search, IndexedRoots roots) {
    /// <exception cref="OperationCanceledException">The call was cancelled.</exception>
    public async Task<PipeResponse> HandleAsync(string line, CancellationToken cancellationToken) {
        try {
            var request = JsonSerializer.Deserialize<PipeRequest>(line, PipeJson.Options) ?? throw new JsonException("the request is null");
            return new PipeResponse(await AnswerAsync(request, cancellationToken), null);
        } catch (IndexUnavailableException ex) {
            return new PipeResponse(null, ex.Message);
        } catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested) {
            Log.Error(ex, "a request failed");
            return new PipeResponse(null, $"the daemon failed: {ex.Message}; see {Log.FilePath}");
        }
    }

    private async Task<string> AnswerAsync(PipeRequest request, CancellationToken cancellationToken) {
        return request.Method switch {
            PipeMethods.SearchText => await search.SearchTextAsync(Arguments<TextSearchRequest>(request), cancellationToken),
            PipeMethods.SearchFiles => await search.SearchFilesAsync(Arguments<FileSearchRequest>(request), cancellationToken),
            PipeMethods.EnsureIndexed => await roots.EnsureIndexedAsync(Arguments<PathRequest>(request).Path, cancellationToken),
            PipeMethods.RemoveIndexed => await roots.RemoveIndexedAsync(Arguments<PathRequest>(request).Path, cancellationToken),
            PipeMethods.Status => roots.DescribeStatus(),
            _ => throw new ArgumentException($"unknown method \"{request.Method}\""),
        };
    }

    private static T Arguments<T>(PipeRequest request)
        where T : class {
        return request.Arguments?.Deserialize<T>(PipeJson.Options) ?? throw new JsonException($"{request.Method} needs arguments");
    }
}
