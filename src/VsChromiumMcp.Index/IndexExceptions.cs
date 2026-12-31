namespace VsChromiumMcp.Index;

/// <summary>The indexer answered a request with an error.</summary>
public sealed class IndexRequestException : Exception {
    /// <summary>The JSON-RPC code of a cancelled request.</summary>
    public const int RequestCancelled = -32800;

    public IndexRequestException(int code, string message)
        : base(message) {
        Code = code;
    }

    /// <summary>The JSON-RPC error code.</summary>
    public int Code { get; }
}

/// <summary>The connection to the indexer ended before a request was answered.</summary>
public sealed class IndexConnectionLostException : IOException {
    public IndexConnectionLostException(string message, Exception? inner)
        : base(message, inner) { }
}

/// <summary>The index cannot answer now. The message says why, and is meant for the user.</summary>
public sealed class IndexUnavailableException : Exception {
    public IndexUnavailableException(string message)
        : base(message) { }

    public IndexUnavailableException(string message, Exception inner)
        : base(message, inner) { }
}
