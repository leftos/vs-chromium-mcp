using System.Collections.Concurrent;
using System.Threading.Channels;
using VsChromium.Protocol.Generated;
using VsChromiumMcp.Index;

namespace VsChromiumMcp.Tests;

public sealed partial class IndexHostTests : IAsyncDisposable {
    private const string Root = @"X:\repos";
    private const string OtherRoot = @"X:\other";

    private RecordingClock _clock = new();
    private readonly ConcurrentQueue<string> _journal = new();
    private readonly Channel<FakeChild> _started = Channel.CreateUnbounded<FakeChild>();
    private readonly Channel<string> _logged = Channel.CreateUnbounded<string>();
    private int _childCount;

    // Set by a test before its first call.
    private int _protocolVersion = 1;
    private bool _exitsWhenInputCloses = true;
    private bool _blocksWhenInputCloses;
    private int _treeGetFailures;
    private int _killFailures;
    private IndexHost? _host;

    public async ValueTask DisposeAsync() {
        if (_host is not null) {
            await Hang.Guarded(_host.StopAsync(), "the host to stop");
        }
    }

    [Fact]
    public async Task RunUnitAsync_TwoUnits_SecondStartsAfterLastResponseOfFirst() {
        var host = NewHost(Root);
        var first = host.RunUnitAsync(
            async client => {
                await SearchAsync(client);
                return await SearchAsync(client);
            },
            CancellationToken.None
        );
        var second = RunSearch(host, "second");
        var child = await NextChildAsync();
        child.LoadTree(1, Root);

        Answer(child, await child.NextRequestAsync(), 1);
        var last = await child.NextRequestAsync();
        Assert.DoesNotContain("second unit started", _journal);
        _journal.Enqueue("answering the last request of the first unit");
        Answer(child, last, 2);
        Answer(child, await child.NextRequestAsync(), 3);

        Assert.Equal(2, (await Hang.Guarded(first, "the first unit")).Value);
        Assert.Equal(3, (await Hang.Guarded(second, "the second unit")).Value);
        AssertJournalOrder("answering the last request of the first unit", "second unit started");
    }

    [Fact]
    public async Task RunUnitAsync_CallerCancels_SlotIsHeldUntilResponse() {
        var host = NewHost(Root);
        using var cancellation = new CancellationTokenSource();
        var first = host.RunUnitAsync(SearchAsync, cancellation.Token);
        var child = await NextChildAsync();
        child.LoadTree(1, Root);
        var search = await child.NextRequestAsync();
        var second = RunSearch(host, "second");

        await cancellation.CancelAsync();
        Assert.Equal("$/cancelRequest", (await child.NextRequestAsync()).Method);
        Assert.DoesNotContain("second unit started", _journal);
        _journal.Enqueue("answering the cancelled request");
        child.RespondCancelled(search);
        Answer(child, await child.NextRequestAsync(), 2);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Hang.Guarded(first, "the cancelled unit"));
        Assert.Equal(2, (await Hang.Guarded(second, "the second unit")).Value);
        AssertJournalOrder("answering the cancelled request", "second unit started");
    }

    [Fact]
    public async Task RunUnitAsync_LoadingDuringEachRun_RunsAgainTwiceThenSaysFilesChanged() {
        var host = NewHost(Root);
        var unit = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        var child = await NextChildAsync();
        child.LoadTree(1, Root);

        for (var run = 1; run <= 3; run++) {
            var search = await child.NextRequestAsync();
            child.Notify(ProtocolMethods.IndexLoading);
            child.Notify(ProtocolMethods.IndexLoaded, 1);
            Answer(child, search, run);
        }

        var result = await Hang.Guarded(unit, "the unit");
        Assert.Equal(3, result.Value);
        Assert.True(result.FilesChanged);
    }

    [Fact]
    public async Task RunUnitAsync_LoadingProgress_AnswersOnlyFromARunAfterReady() {
        var host = NewHost(Root);
        var unit = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        var child = await NextChildAsync();
        child.LoadTree(1, Root);

        // More runs than a complete load would get, so none of these answers may go out.
        for (var run = 1; run <= 4; run++) {
            var search = await child.NextRequestAsync();
            child.Notify(ProtocolMethods.IndexLoading);
            child.Notify(ProtocolMethods.IndexLoadingProgress);
            Answer(child, search, run);
            await child.WaitHandledAsync();
            Assert.False(unit.IsCompleted);
            child.Notify(ProtocolMethods.IndexLoaded, 1);
        }
        Answer(child, await child.NextRequestAsync(), 5);

        var result = await Hang.Guarded(unit, "the unit");
        Assert.Equal(5, result.Value);
        Assert.False(result.FilesChanged);
    }

    [Fact]
    public async Task RunUnitAsync_CancelledByServer_IsSentAgain() {
        var host = NewHost(Root);
        var unit = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        var child = await NextChildAsync();
        child.LoadTree(1, Root);

        child.RespondCancelled(await child.NextRequestAsync());
        Answer(child, await child.NextRequestAsync(), 2);

        Assert.Equal(2, (await Hang.Guarded(unit, "the unit")).Value);
    }

    [Fact]
    public async Task RunUnitAsync_ChildExitsBeforeReady_NewChildAnswers() {
        var host = NewHost(Root);
        var unit = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        (await NextChildAsync()).Exit(5);

        var child = await NextChildAsync();
        child.LoadTree(1, Root);
        Answer(child, await child.NextRequestAsync(), 1);

        Assert.Equal(1, (await Hang.Guarded(unit, "the unit")).Value);
        Assert.Equal(5, host.Status.LastExitCode);
        AssertJournalOrder("child 1 exited", "child 2 started");
    }

    [Fact]
    public async Task RunUnitAsync_ChildExitsDuringUnitTwice_FailsAsCrashedByTheSearch() {
        var host = NewHost(Root);
        var unit = host.RunUnitAsync(SearchAsync, CancellationToken.None);

        for (var run = 1; run <= 2; run++) {
            var child = await NextChildAsync();
            child.LoadTree(1, Root);
            await child.NextRequestAsync();
            child.Exit(5);
        }

        var error = await Assert.ThrowsAsync<IndexUnavailableException>(() => Hang.Guarded(unit, "the unit to fail"));
        Assert.Contains("this search crashed the indexer", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunUnitAsync_ThreeUnaskedExits_FailsAtOnceUntilAMinuteHasPassed() {
        var host = NewHost(Root);
        var waiting = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        for (var exit = 1; exit <= 3; exit++) {
            (await NextChildAsync()).Exit(77);
        }
        await Assert.ThrowsAsync<IndexUnavailableException>(() => Hang.Guarded(waiting, "the waiting unit to fail"));

        // The clock stands still, so only an immediate failure can end this call.
        var refused = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        var error = await Assert.ThrowsAsync<IndexUnavailableException>(() => Hang.Guarded(refused, "the refused unit"));
        Assert.Contains("exit code 77", error.Message, StringComparison.Ordinal);
        Assert.Contains("daemon.log", error.Message, StringComparison.Ordinal);
        Assert.Equal(IndexProcessState.Failed, host.Status.State);
        Assert.Equal(3, _childCount);

        _clock.Advance(TimeSpan.FromMinutes(1));
        var retried = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        var child = await NextChildAsync();
        child.LoadTree(1, Root);
        Answer(child, await child.NextRequestAsync(), 1);
        Assert.Equal(1, (await Hang.Guarded(retried, "the retried unit")).Value);
    }

    [Fact]
    public async Task RunUnitAsync_ArrivesWhileIdleChildStops_NewChildAnswersAfterTheExit() {
        _exitsWhenInputCloses = false;
        var host = NewHost(Root);
        var first = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        var idle = await NextChildAsync();
        idle.LoadTree(1, Root);
        Answer(idle, await idle.NextRequestAsync(), 1);
        await Hang.Guarded(first, "the first unit");

        _exitsWhenInputCloses = true;
        _clock.Advance(TimeSpan.FromMinutes(30));
        await Hang.Guarded(idle.InputClosed, "the input of the idle child to be closed");
        var late = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        Assert.Equal(1, _childCount);
        idle.Exit(0);
        var child = await NextChildAsync();
        child.LoadTree(1, Root);
        Answer(child, await child.NextRequestAsync(), 2);

        Assert.Equal(2, (await Hang.Guarded(late, "the late unit")).Value);
        AssertJournalOrder("child 1 exited", "child 2 started");
    }

    [Fact]
    public async Task RunUnitAsync_NotReadyFor30Seconds_FailsWithTheReason() {
        var host = NewHost(Root);
        var unit = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        var child = await NextChildAsync();
        child.Notify(ProtocolMethods.IndexScanStarted);
        await child.WaitHandledAsync();

        _clock.Advance(TimeSpan.FromSeconds(30));

        var error = await Assert.ThrowsAsync<IndexUnavailableException>(() => Hang.Guarded(unit, "the unit to fail"));
        Assert.Contains("scanning the folders", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunUnitAsync_NotReadyFor2MinutesWithCallsWaiting_RestartsTheChild() {
        var host = NewHost(Root);
        Task<UnitResult<int>> unit = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        var stuck = await NextChildAsync();
        for (var call = 1; call <= 3; call++) {
            _clock.Advance(TimeSpan.FromSeconds(30));
            await Assert.ThrowsAsync<IndexUnavailableException>(() => Hang.Guarded(unit, "a waiting unit to fail"));
            unit = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        }
        _clock.Advance(TimeSpan.FromSeconds(15));
        var last = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        // Any notification makes the host look again at how long it has waited; it then waits for what is left.
        stuck.Notify(ProtocolMethods.IndexProgress);
        await _clock.WaitForTimerAsync(TimeSpan.FromSeconds(15));
        Assert.False(stuck.InputClosed.IsCompleted);

        _clock.Advance(TimeSpan.FromSeconds(15));

        await Hang.Guarded(stuck.InputClosed, "the stuck child to be stopped");
        var child = await NextChildAsync();
        child.LoadTree(1, Root);
        await Assert.ThrowsAsync<IndexUnavailableException>(() => Hang.Guarded(unit, "the unit at its deadline to fail"));
        Answer(child, await child.NextRequestAsync(), 1);
        Assert.Equal(1, (await Hang.Guarded(last, "the last unit")).Value);
    }

    [Fact]
    public async Task RunUnitAsync_RequestUnansweredFor60Seconds_KillsTheChildAndTheNextUnitAnswers() {
        _exitsWhenInputCloses = false;
        var host = NewHost(Root);
        var hung = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        var child = await NextChildAsync();
        child.LoadTree(1, Root);
        await child.NextRequestAsync();
        _clock.Advance(TimeSpan.FromSeconds(59));
        var behind = RunSearch(host, "second");
        Assert.False(child.Exited.IsCompleted);

        _clock.Advance(TimeSpan.FromSeconds(1));

        var error = await Assert.ThrowsAsync<IndexUnavailableException>(() => Hang.Guarded(hung, "the hung unit to fail"));
        Assert.Equal("the search took longer than 60 s and was stopped; narrow it or use rg", error.Message);
        var next = await NextChildAsync();
        next.LoadTree(1, Root);
        Answer(next, await next.NextRequestAsync(), 2);
        Assert.Equal(2, (await Hang.Guarded(behind, "the second unit")).Value);
        AssertJournalOrder("child 1 exited", "child 2 started");
        Assert.Single(_journal, "child 2 got search/code");
        _exitsWhenInputCloses = true;
        next.Exit(0);
    }

    [Fact]
    public async Task RunUnitAsync_ThreeHungRequests_DoNotCountAsUnaskedExits() {
        var host = NewHost(Root);
        for (var run = 1; run <= 3; run++) {
            var hung = host.RunUnitAsync(SearchAsync, CancellationToken.None);
            var child = await NextChildAsync();
            child.LoadTree(1, Root);
            await child.NextRequestAsync();
            _clock.Advance(TimeSpan.FromSeconds(60));
            await Assert.ThrowsAsync<IndexUnavailableException>(() => Hang.Guarded(hung, "the hung unit to fail"));
        }

        var unit = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        var last = await NextChildAsync();
        last.LoadTree(1, Root);
        Answer(last, await last.NextRequestAsync(), 4);
        Assert.Equal(4, (await Hang.Guarded(unit, "the last unit")).Value);
    }

    [Fact]
    public async Task RunUnitAsync_RootMissingFromTree_WaitsUntilTheTreeListsIt() {
        var host = NewHost(Root, OtherRoot);
        var early = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        var child = await NextChildAsync();
        child.LoadTree(1, Root);
        await WaitForLogAsync($"root {OtherRoot} is not indexed");

        _clock.Advance(TimeSpan.FromSeconds(30));
        var error = await Assert.ThrowsAsync<IndexUnavailableException>(() => Hang.Guarded(early, "the early unit to fail"));
        Assert.Contains($"root {OtherRoot} is not indexed", error.Message, StringComparison.Ordinal);

        var late = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        child.LoadTree(2, Root, OtherRoot);
        Answer(child, await child.NextRequestAsync(), 2);
        Assert.Equal(2, (await Hang.Guarded(late, "the late unit")).Value);
        Assert.Single(_journal, "child 1 got search/code");
    }

    [Fact]
    public async Task RunUnitAsync_ServerSpeaksAnotherProtocolVersion_FailsNamingBoth() {
        _protocolVersion = 2;
        var host = NewHost(Root);

        var unit = host.RunUnitAsync(SearchAsync, CancellationToken.None);

        var error = await Assert.ThrowsAsync<IndexUnavailableException>(() => Hang.Guarded(unit, "the unit to fail"));
        Assert.Contains("protocol version 2", error.Message, StringComparison.Ordinal);
        Assert.Contains("version 1", error.Message, StringComparison.Ordinal);
    }

    private IndexHost NewHost(params string[] roots) {
        _host = new IndexHost(StartChild, roots, _clock, line => _logged.Writer.TryWrite(line), "daemon.log");
        return _host;
    }

    private FakeChild StartChild() {
        _childCount++;
        var child = new FakeChild($"child {_childCount}", _journal) {
            ProtocolVersion = _protocolVersion,
            ExitsWhenInputCloses = _exitsWhenInputCloses,
            BlocksWhenInputCloses = _blocksWhenInputCloses,
            TreeGetFailures = _treeGetFailures,
            KillFailures = _killFailures,
        };
        _started.Writer.TryWrite(child);
        return child;
    }

    private Task<FakeChild> NextChildAsync() {
        return Hang.Guarded(_started.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask(), "a child to be started");
    }

    private async Task WaitForLogAsync(string line) {
        while (await Hang.Guarded(_logged.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask(), $"the log line \"{line}\"") != line) { }
    }

    private Task<UnitResult<int>> RunSearch(IndexHost host, string name) {
        return host.RunUnitAsync(
            client => {
                _journal.Enqueue($"{name} unit started");
                return SearchAsync(client);
            },
            CancellationToken.None
        );
    }

    private static async Task<int> SearchAsync(IndexUnitClient client) {
        var result = await client.SearchCodeAsync(new SearchParams { Query = new SearchQuery { Text = "text" }, MaxResults = 10 });
        return result.HitCount;
    }

    private static void Answer(FakeChild child, FakeRequest request, int hitCount) {
        Assert.Equal(ProtocolMethods.SearchCode, request.Method);
        child.Respond(request, new SearchCodeResult { HitCount = hitCount });
    }

    private void AssertJournalOrder(string first, string second) {
        var journal = _journal.ToList();
        Assert.Contains(first, journal);
        Assert.Contains(second, journal);
        Assert.True(journal.IndexOf(first) < journal.IndexOf(second), $"\"{first}\" came after \"{second}\"");
    }
}
