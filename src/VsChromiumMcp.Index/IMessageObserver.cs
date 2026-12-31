using System.Text.Json;

namespace VsChromiumMcp.Index;

/// <summary>Sees every message of a connection, in the order read, on the read loop.</summary>
internal interface IMessageObserver {
    /// <summary>A notification was read. The parameters are valid during the call only.</summary>
    void OnNotification(string method, JsonElement parameters);

    /// <summary>The response to a request was read; the request completes after this call.</summary>
    void OnResponse(long id, string method);

    /// <summary>The stream ended; the waiting requests fail after this call.</summary>
    void OnConnectionLost();
}
