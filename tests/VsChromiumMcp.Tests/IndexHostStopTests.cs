using VsChromium.Protocol.Generated;
using VsChromiumMcp.Index;

namespace VsChromiumMcp.Tests;

/// <summary>How the host ends a process, and what it does when a process, a check or a call goes wrong.</summary>
public sealed partial class IndexHostTests {
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan KillRetry = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(30);

    [Fact]
    public async Task StopAsync_InputCannotBeClosed_KillsTheChildAfterTheGrace() {
        _blocksWhenInputCloses = true;
        var child = await AnswerOneSearchAsync(NewHost(Root));

        var stop = _host!.StopAsync();
        await Hang.Guarded(child.InputClosed, "the input to be closed");
        await _clock.WaitForTimerAsync(Grace);
        _clock.Advance(Grace);

        await Hang.Guarded(stop, "the host to stop");
        Assert.Equal(-1, _host.Status.LastExitCode);
    }

    [Fact]
    public async Task StopAsync_ChildIgnoresTheClosedInput_IsKilledAfterTheGrace() {
        _exitsWhenInputCloses = false;
        var child = await AnswerOneSearchAsync(NewHost(Root));

        var stop = _host!.StopAsync();
        await Hang.Guarded(child.InputClosed, "the input to be closed");
        await _clock.WaitForTimerAsync(Grace);
        Assert.False(child.Exited.IsCompleted);
        _clock.Advance(Grace);

        await Hang.Guarded(stop, "the host to stop");
        Assert.Equal(-1, _host.Status.LastExitCode);
    }

    [Fact]
    public async Task StopAsync_KillFails_IsRepeatedUntilTheExit() {
        _exitsWhenInputCloses = false;
        _killFailures = 2;
        await AnswerOneSearchAsync(NewHost(Root));

        var stop = _host!.StopAsync();
        await _clock.WaitForTimerAsync(Grace);
        _clock.Advance(Grace);
        for (var failure = 1; failure <= 2; failure++) {
            await WaitForLogAsync("killing the indexer failed: the process cannot be killed now");
            _clock.Advance(KillRetry);
        }

        await Hang.Guarded(stop, "the host to stop");
        Assert.Equal(-1, _host.Status.LastExitCode);
    }

    [Fact]
    public async Task StopAsync_LogThrows_StopsAllTheSame() {
        _host = new IndexHost(StartChild, [Root], _clock, _ => throw new IOException("the disk is full"), "daemon.log");
        var child = await AnswerOneSearchAsync(_host);

        await Hang.Guarded(_host.StopAsync(), "the host to stop");

        Assert.True(child.Exited.IsCompleted);
        Assert.Equal(0, _host.Status.LastExitCode);
    }

    [Fact]
    public async Task IdleTimer_FiresEarly_StillStopsTheChild() {
        _clock = new RecordingClock { EarlyDueTime = IdleLimit };
        var child = await AnswerOneSearchAsync(NewHost(Root));

        _clock.Advance(IdleLimit - TimeSpan.FromMilliseconds(1));
        _clock.Advance(TimeSpan.FromMilliseconds(1));

        await Hang.Guarded(child.InputClosed, "the idle child to be stopped");
    }

    [Fact]
    public async Task RunUnitAsync_UnitThrowsWhileFilesChange_IsRunAgain() {
        var host = NewHost(Root);
        var runs = 0;
        var unit = host.RunUnitAsync(
            async client => {
                var hitCount = await SearchAsync(client);
                return ++runs == 1 ? throw new InvalidOperationException("the parts do not fit together") : hitCount;
            },
            CancellationToken.None
        );
        var child = await NextChildAsync();
        child.LoadTree(1, Root);
        var search = await child.NextRequestAsync();
        child.Notify(ProtocolMethods.IndexLoading);
        child.Notify(ProtocolMethods.IndexLoaded, 1);
        Answer(child, search, 1);

        Answer(child, await child.NextRequestAsync(), 2);

        Assert.Equal(2, (await Hang.Guarded(unit, "the unit")).Value);
    }

    [Fact]
    public async Task RunUnitAsync_UnitThrowsInEveryRunWhileFilesChange_PassesTheErrorOn() {
        var host = NewHost(Root);
        var unit = host.RunUnitAsync<int>(
            async client => {
                await SearchAsync(client);
                throw new InvalidOperationException("it never works");
            },
            CancellationToken.None
        );
        var child = await NextChildAsync();
        child.LoadTree(1, Root);
        for (var run = 1; run <= 3; run++) {
            var search = await child.NextRequestAsync();
            child.Notify(ProtocolMethods.IndexLoading);
            child.Notify(ProtocolMethods.IndexLoaded, 1);
            Answer(child, search, run);
        }

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Hang.Guarded(unit, "the unit to fail"));
        Assert.Equal("it never works", error.Message);
    }

    [Fact]
    public async Task CheckRoots_FailsOnce_IsRepeatedAtOnce() {
        _treeGetFailures = 1;

        await AnswerOneSearchAsync(NewHost(Root));

        Assert.Equal(2, _journal.Count(entry => entry == "child 1 got tree/get"));
    }

    [Fact]
    public async Task CheckRoots_FailsTwice_IsRepeatedAtTheNextNotification() {
        _treeGetFailures = 2;
        var host = NewHost(Root);
        var unit = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        var child = await NextChildAsync();
        child.LoadTree(1, Root);
        await WaitForFailedChecksAsync(2);

        child.Notify(ProtocolMethods.IndexProgress);

        Answer(child, await child.NextRequestAsync(), 1);
        Assert.Equal(1, (await Hang.Guarded(unit, "the unit")).Value);
    }

    [Fact]
    public async Task CheckRoots_KeepsFailing_IsRepeatedAfter1And2And4Seconds() {
        _treeGetFailures = 4;
        var host = NewHost(Root);
        var unit = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        var child = await NextChildAsync();
        child.LoadTree(1, Root);

        await WaitForFailedChecksAsync(2);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await WaitForFailedChecksAsync(1);
        _clock.Advance(TimeSpan.FromSeconds(2));
        await WaitForFailedChecksAsync(1);
        _clock.Advance(TimeSpan.FromSeconds(4));

        Answer(child, await child.NextRequestAsync(), 1);
        Assert.Equal(1, (await Hang.Guarded(unit, "the unit")).Value);
    }

    [Fact]
    public async Task RestartAsync_OtherRoots_NextChildIsCheckedAgainstThem() {
        var host = NewHost(Root);
        await AnswerOneSearchAsync(host);

        await Hang.Guarded(host.RestartAsync([OtherRoot]), "the restart");
        var unit = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        var child = await NextChildAsync();
        child.LoadTree(1, OtherRoot);
        Answer(child, await child.NextRequestAsync(), 2);

        Assert.Equal(2, (await Hang.Guarded(unit, "the unit")).Value);
    }

    [Fact]
    public async Task OutputCloses_ProcessRunsOn_IsStoppedAndReplaced() {
        var host = NewHost(Root);
        var unit = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        var broken = await NextChildAsync();

        broken.CloseOutput();

        await Hang.Guarded(broken.InputClosed, "the broken child to be stopped");
        var child = await NextChildAsync();
        child.LoadTree(1, Root);
        Answer(child, await child.NextRequestAsync(), 1);
        Assert.Equal(1, (await Hang.Guarded(unit, "the unit")).Value);
        AssertJournalOrder("child 1 exited", "child 2 started");
    }

    [Fact]
    public async Task UnaskedExits_MoreThan5MinutesApart_NeverFailTheHost() {
        var host = NewHost(Root);
        for (var exit = 1; exit <= 4; exit++) {
            var child = await AnswerOneSearchAsync(host);
            child.Exit(5);
            await WaitForLogAsync("the indexer exited with code 5 (unasked)");
            Assert.Equal(IndexProcessState.Stopped, host.Status.State);
            _clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        }
    }

    [Fact]
    public async Task RunUnitAsync_CancelledWhileWaitingForTheSlot_EndsAtOnceAndLosesItsPlace() {
        var host = NewHost(Root);
        using var cancellation = new CancellationTokenSource();
        var first = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        var child = await NextChildAsync();
        child.LoadTree(1, Root);
        var search = await child.NextRequestAsync();
        var waiting = host.RunUnitAsync(SearchAsync, cancellation.Token);
        var last = RunSearch(host, "last");

        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Hang.Guarded(waiting, "the cancelled unit"));

        Assert.False(first.IsCompleted);
        Answer(child, search, 1);
        Answer(child, await child.NextRequestAsync(), 2);
        Assert.Equal(1, (await Hang.Guarded(first, "the first unit")).Value);
        Assert.Equal(2, (await Hang.Guarded(last, "the last unit")).Value);
    }

    [Fact]
    public async Task RunUnitAsync_CancelledWhileWaitingForReady_EndsAtOnceAndFreesTheSlot() {
        var host = NewHost(Root);
        using var cancellation = new CancellationTokenSource();
        var waiting = host.RunUnitAsync(SearchAsync, cancellation.Token);
        var child = await NextChildAsync();

        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Hang.Guarded(waiting, "the cancelled unit"));

        var next = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        child.LoadTree(1, Root);
        Answer(child, await child.NextRequestAsync(), 1);
        Assert.Equal(1, (await Hang.Guarded(next, "the next unit")).Value);
    }

    // Returns the child that answered, with nothing left for it to do.
    private async Task<FakeChild> AnswerOneSearchAsync(IndexHost host) {
        var unit = host.RunUnitAsync(SearchAsync, CancellationToken.None);
        var child = await NextChildAsync();
        child.LoadTree(1, Root);
        Answer(child, await child.NextRequestAsync(), 1);
        await Hang.Guarded(unit, "the unit");
        return child;
    }

    private async Task WaitForFailedChecksAsync(int count) {
        for (var failure = 1; failure <= count; failure++) {
            await WaitForLogAsync("asking the indexer for its folders failed: no tree now");
        }
    }
}
