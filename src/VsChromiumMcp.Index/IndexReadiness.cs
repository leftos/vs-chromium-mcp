using VsChromium.Protocol.Generated;

namespace VsChromiumMcp.Index;

/// <summary>
/// Decides from the notifications of the indexer, in the order read, whether its index matches the files on
/// disk. It has no I/O, no clock and no lock: its caller feeds it one notification at a time.
/// </summary>
internal sealed class IndexReadiness {
    private const string WaitingForScan = "waiting for a new scan of the folders";

    private bool _isConnectionLost;
    private bool _isLoaded;
    private bool _scanStartedSinceYield;
    private long? _scannedVersion;
    private IndexingStatus? _settledStatus;
    private string _reason = "the indexer is starting";

    /// <summary>True when the index can answer searches.</summary>
    public bool IsReady => _isLoaded && !_isConnectionLost && StatusBlocker is null;

    /// <summary>Why the index is not ready, or null when it is.</summary>
    public string? NotReadyReason => IsReady ? null : _isConnectionLost ? "the indexer has exited" : StatusBlocker ?? _reason;

    /// <summary>The version of the file system tree of the last complete load, or null before the first.</summary>
    public long? TreeVersion { get; private set; }

    /// <summary>How many loads have started.</summary>
    public int LoadingCount { get; private set; }

    /// <summary>How many times a partial index was published.</summary>
    public int LoadingProgressCount { get; private set; }

    // "busy" hides the other states, so it says nothing about whether they have ended.
    private string? StatusBlocker =>
        _settledStatus switch {
            IndexingStatus.Yield => "the indexer missed file changes and has to scan again",
            IndexingStatus.Paused => "indexing is paused",
            _ => null,
        };

    public void ScanStarted() {
        _scanStartedSinceYield = true;
        TurnOff("scanning the folders");
    }

    public void ScanFinished(ScanFinishedParams scan) {
        if (scan.Error is not null) {
            _scannedVersion = null;
            TurnOff($"scanning the folders failed: {scan.Error.Message}");
            return;
        }
        _scannedVersion = scan.NewVersion;
    }

    public void Loading() {
        LoadingCount++;
        TurnOff("loading files");
    }

    public void LoadingProgress() {
        LoadingProgressCount++;
        TurnOff("loading files");
    }

    public void Loaded(FilesLoadedParams load) {
        if (load.Error is not null) {
            TurnOff($"loading files failed: {load.Error.Message}");
        } else if (load.FromCache == true) {
            TurnOff("checking the cached index against the files");
        } else if (!_scanStartedSinceYield || _scannedVersion is null) {
            TurnOff(WaitingForScan);
        } else if (load.TreeVersion != _scannedVersion) {
            TurnOff("loading the files of a newer scan");
        } else {
            _isLoaded = true;
            TreeVersion = load.TreeVersion;
        }
    }

    public void StateChanged(IndexingStatus status) {
        if (status == IndexingStatus.Busy) {
            return;
        }
        _settledStatus = status;
        if (status == IndexingStatus.Yield) {
            _scanStartedSinceYield = false;
        }
        if (StatusBlocker is not null) {
            TurnOff(WaitingForScan);
        }
    }

    /// <summary>The index is never ready again; the next process gets its own instance.</summary>
    public void ConnectionLost() {
        _isConnectionLost = true;
    }

    private void TurnOff(string reason) {
        _isLoaded = false;
        _reason = reason;
    }
}
