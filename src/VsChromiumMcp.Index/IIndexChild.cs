namespace VsChromiumMcp.Index;

/// <summary>A running indexer process, as <see cref="IndexHost"/> needs it.</summary>
public interface IIndexChild : IDisposable {
    /// <summary>The stream requests are written to (the standard input of the process).</summary>
    Stream Input { get; }

    /// <summary>The stream messages are read from (the standard output of the process). It ends when the process exits.</summary>
    Stream Output { get; }

    /// <summary>Ends when the process has exited, with its exit code. Never faults.</summary>
    Task<int> Exited { get; }

    /// <summary>Closes the input, which asks the process to exit.</summary>
    void CloseInput();

    /// <summary>Ends the process at once.</summary>
    void Kill();
}
