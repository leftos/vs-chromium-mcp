namespace VsChromiumMcp.Index;

/// <summary>The state of the indexer process.</summary>
public enum IndexProcessState {
    /// <summary>Not running; the next call starts it.</summary>
    Stopped,

    /// <summary>Running, though its index may not be ready.</summary>
    Running,

    /// <summary>It could not be kept running; calls fail until a retry is due.</summary>
    Failed,
}

/// <summary>What <see cref="IndexHost"/> knows about the indexer.</summary>
/// <param name="State">The state of the process.</param>
/// <param name="NotReadyReason">Why searches cannot be answered now, or null when they can.</param>
/// <param name="LastIndexUpdateUtc">When the last complete load was reported, or null before the first.</param>
/// <param name="LastExitCode">The exit code of the last process that ended, or null when none has.</param>
public sealed record IndexHostStatus(IndexProcessState State, string? NotReadyReason, DateTimeOffset? LastIndexUpdateUtc, int? LastExitCode);

/// <summary>The answer of a unit.</summary>
/// <param name="Value">What the unit returned.</param>
/// <param name="FilesChanged">True when files changed while the unit ran, so its parts may not fit together.</param>
public sealed record UnitResult<T>(T Value, bool FilesChanged);
