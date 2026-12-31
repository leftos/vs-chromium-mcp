using System.Globalization;
using VsChromium.Protocol.Generated;
using VsChromiumMcp.Index;

namespace VsChromiumMcp.Tests;

public class IndexReadinessTests {
    private const string MakeReady = "scanStarted, scanFinished 1, loaded 1, ON, ";

    // A step is a notification and its version; ON and OFF check the state at that point.
    [Theory]
    [InlineData("cold start", "busy, scanStarted, scanFinished 1, idle, OFF, loading, OFF, busy, OFF, loaded 1, ON, idle, ON")]
    [InlineData("cold start up to the first idle", "busy, scanStarted, scanFinished 1, idle, OFF")]
    [InlineData("loaded before its busy", "scanStarted, scanFinished 1, loaded 1, ON, busy, ON")]
    [InlineData("loaded from the cache", "scanStarted, scanFinished 1, loadedFromCache 1, OFF")]
    [InlineData("cache verified", "scanStarted, scanFinished 1, loadedFromCache 1, OFF, scanStarted, scanFinished 2, loaded 2, ON")]
    [InlineData("load failed", "scanStarted, scanFinished 1, loadedError 1, OFF")]
    [InlineData("scan failed", "scanStarted, scanFinishedError 1, OFF")]
    [InlineData("loaded an older version", "scanStarted, scanFinished 2, loaded 1, OFF")]
    [InlineData("ready, then loading", MakeReady + "loading, OFF")]
    [InlineData("ready, then loadingProgress", MakeReady + "loadingProgress, OFF")]
    [InlineData("ready, then yield", MakeReady + "yield, OFF")]
    [InlineData("yield, then a load without a scan", MakeReady + "yield, loading, loaded 1, OFF")]
    [InlineData("yield, then a scan and a load", MakeReady + "yield, busy, scanStarted, scanFinished 2, loaded 2, OFF, idle, ON")]
    [InlineData("ready, then paused", MakeReady + "paused, OFF")]
    [InlineData("ready, then connection lost", MakeReady + "connectionLost, OFF")]
    [InlineData("ready, then a small update", MakeReady + "loading, OFF, loaded 1, ON")]
    [InlineData("ready, then scanStarted", MakeReady + "scanStarted, OFF")]
    [InlineData("a failed scan, then a small update", MakeReady + "scanStarted, scanFinishedError 2, loading, loaded 1, OFF")]
    public void IsReady_AfterSequence_MatchesTable(string name, string sequence) {
        var readiness = new IndexReadiness();

        foreach (var step in sequence.Split(", ")) {
            if (step is "ON" or "OFF") {
                Assert.True(readiness.IsReady == (step == "ON"), $"{name}: expected {step}, reason: {readiness.NotReadyReason}");
                Assert.Equal(readiness.IsReady, readiness.NotReadyReason is null);
            } else {
                Feed(readiness, step);
            }
        }
    }

    private static void Feed(IndexReadiness readiness, string step) {
        var parts = step.Split(' ');
        var version = parts.Length > 1 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : 0;
        var error = parts[0].EndsWith("Error", StringComparison.Ordinal) ? new ErrorInfo { Message = "failed" } : null;
        switch (parts[0]) {
            case "scanStarted":
                readiness.ScanStarted();
                break;
            case "scanFinished" or "scanFinishedError":
                readiness.ScanFinished(new ScanFinishedParams { NewVersion = version, Error = error });
                break;
            case "loading":
                readiness.Loading();
                break;
            case "loadingProgress":
                readiness.LoadingProgress();
                break;
            case "loaded" or "loadedError" or "loadedFromCache":
                bool? fromCache = parts[0] == "loadedFromCache" ? true : null;
                readiness.Loaded(new FilesLoadedParams { TreeVersion = version, Error = error, FromCache = fromCache });
                break;
            case "connectionLost":
                readiness.ConnectionLost();
                break;
            default:
                readiness.StateChanged(Enum.Parse<IndexingStatus>(parts[0], ignoreCase: true));
                break;
        }
    }
}
