using System.Text.Json.Serialization.Metadata;
using VsChromium.Protocol.Generated;

namespace VsChromiumMcp.Index;

/// <summary>
/// The requests a unit may send. It works only while its unit runs, and remembers what interrupted the unit,
/// also when the unit itself hides the exception.
/// </summary>
public sealed class IndexUnitClient {
    private readonly JsonRpcConnection _connection;
    private readonly TimeProvider _clock;
    private readonly Action _onTimedOut;
    private readonly CancellationToken _cancellationToken;
    private readonly Lock _lock = new();
    private readonly List<Task> _requests = [];
    private volatile bool _isTimedOut;
    private bool _isClosed;

    /// <param name="connection">Where the requests go.</param>
    /// <param name="roots">The folders the indexer was started with.</param>
    /// <param name="clock">Measures how long a request waits for its response.</param>
    /// <param name="onTimedOut">Called on a timer when a request has waited too long; it must end the connection.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    internal IndexUnitClient(
        JsonRpcConnection connection,
        IReadOnlyList<string> roots,
        TimeProvider clock,
        Action onTimedOut,
        CancellationToken cancellationToken
    ) {
        _connection = connection;
        Roots = roots;
        _clock = clock;
        _onTimedOut = onTimedOut;
        _cancellationToken = cancellationToken;
    }

    /// <summary>The folders the indexer that answers this unit was started with.</summary>
    public IReadOnlyList<string> Roots { get; }

    /// <summary>How long a request may wait for its response.</summary>
    internal static TimeSpan RequestLimit { get; } = TimeSpan.FromSeconds(60);

    internal bool IsTimedOut => _isTimedOut;

    internal bool IsConnectionLost { get; private set; }

    internal bool IsCancelledByServer { get; private set; }

    /// <summary>Searches the text of the indexed files.</summary>
    public Task<SearchCodeResult> SearchCodeAsync(SearchParams parameters) {
        var context = ProtocolJsonContext.Default;
        return Send(ProtocolMethods.SearchCode, parameters, context.SearchParams, context.SearchCodeResult);
    }

    /// <summary>Searches the paths of the indexed files.</summary>
    public Task<SearchPathsResult> SearchPathsAsync(SearchParams parameters) {
        var context = ProtocolJsonContext.Default;
        return Send(ProtocolMethods.SearchPaths, parameters, context.SearchParams, context.SearchPathsResult);
    }

    /// <summary>Reads the file statistics of a folder.</summary>
    public Task<DirectoryDetails> GetDirectoryDetailsAsync(DirectoryDetailsParams parameters) {
        var context = ProtocolJsonContext.Default;
        return Send(ProtocolMethods.TreeDirectoryDetails, parameters, context.DirectoryDetailsParams, context.DirectoryDetails);
    }

    /// <summary>Refuses further requests and waits for the responses to those sent.</summary>
    internal async Task CloseAsync() {
        Task[] requests;
        lock (_lock) {
            _isClosed = true;
            requests = [.. _requests];
        }
        foreach (var request in requests) {
            // The unit was given the outcome of its request; only its end matters here.
            await request.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private Task<TResult> Send<TParams, TResult>(
        string method,
        TParams parameters,
        JsonTypeInfo<TParams> parametersType,
        JsonTypeInfo<TResult> resultType
    ) {
        lock (_lock) {
            if (_isClosed) {
                throw new InvalidOperationException($"{method} was sent after its unit had ended");
            }
            var request = SendAsync(method, parameters, parametersType, resultType);
            _requests.Add(request);
            return request;
        }
    }

    private async Task<TResult> SendAsync<TParams, TResult>(
        string method,
        TParams parameters,
        JsonTypeInfo<TParams> parametersType,
        JsonTypeInfo<TResult> resultType
    ) {
        // The timer runs before the request is written, since a hung server also stops reading.
        await using var limit = _clock.CreateTimer(_ => TimeOut(), null, RequestLimit, Timeout.InfiniteTimeSpan);
        try {
            return await _connection.SendAsync(method, parameters, parametersType, resultType, _cancellationToken);
        } catch (IndexConnectionLostException) {
            IsConnectionLost = true;
            throw;
        } catch (IndexRequestException ex) when (ex.Code == IndexRequestException.RequestCancelled) {
            IsCancelledByServer = true;
            throw;
        }
    }

    private void TimeOut() {
        _isTimedOut = true;
        _onTimedOut();
    }
}
