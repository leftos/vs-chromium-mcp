using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.Time.Testing;
using VsChromium.Protocol.Generated;
using VsChromiumMcp.Index;
using VsChromiumMcp.Shared;

namespace VsChromiumMcp.Tests;

/// <summary>What needs no real server: the refusals, and the answers to what the server seldom does.</summary>
public sealed class SearchServiceTests : IAsyncDisposable {
    private readonly TestTree _tree = new();
    private readonly Channel<FakeChild> _started = Channel.CreateUnbounded<FakeChild>();
    private readonly string _root;
    private readonly string _registryFile;
    private readonly IndexHost _host;
    private readonly IndexedRoots _roots;
    private readonly SearchService _service;

    public SearchServiceTests() {
        _root = _tree.AddProject("root");
        var home = _tree.AddFolder("home");
        _registryFile = Path.Combine(home, "projects.json");
        var registry = new RootRegistry(home);
        registry.Register(_root);
        _host = new IndexHost(StartChild, [], new FakeTimeProvider(), _ => { }, "daemon.log");
        _roots = new IndexedRoots(registry, _host, "daemon.log");
        _service = new SearchService(_host, _roots);
    }

    public async ValueTask DisposeAsync() {
        await Hang.Guarded(_host.StopAsync(), "the host to stop");
        _tree.Dispose();
    }

    [Theory]
    [InlineData("")]
    [InlineData("repo")]
    [InlineData("X:repo")]
    [InlineData("/mnt/x/dev/repo")]
    public async Task Search_FolderNotAbsolute_IsRefused(string folder) {
        await AssertRefusedAsync(folder, $@"folder must be an absolute Windows path, such as X:\dev\repo: {folder}");
    }

    [Fact]
    public async Task Search_FolderDoesNotExist_IsRefused() {
        var folder = Path.Combine(_root, "none");

        await AssertRefusedAsync(folder, $"no such folder: {folder}");
    }

    [Fact]
    public async Task Search_FolderOutsideEveryRoot_IsRefused() {
        // The name of the root is the start of this name, so a comparison of plain texts would let it in.
        var folder = _tree.AddFolder("root2");

        await AssertRefusedAsync(folder, $"{folder} is not indexed; use rg");
    }

    [Theory]
    [InlineData("a;b")]
    [InlineData("-a")]
    [InlineData(@"a\-b\c")]
    public async Task Search_FolderNameThePatternCannotHold_IsRefused(string relativePath) {
        var folder = _tree.AddFolder(Path.Combine("root", relativePath));

        await AssertRefusedAsync(folder, $"{folder} has a character the index cannot search by (; or \" or a leading -); use rg");
    }

    [Theory]
    [InlineData("two\nlines")]
    [InlineData("two\rlines")]
    public async Task Search_PatternWithALineBreak_IsRefused(string pattern) {
        Assert.Equal("pattern must be one line", await RefusalAsync(_service.SearchTextAsync(Text(pattern, _root, null), CancellationToken.None)));
        Assert.Equal("pattern must be one line", await RefusalAsync(_service.SearchFilesAsync(Files(pattern, _root), CancellationToken.None)));
    }

    [Fact]
    public async Task SearchText_FileFilterWithAPath_IsRefused() {
        var refusal = await RefusalAsync(_service.SearchTextAsync(Text("text", _root, "src/*.cs"), CancellationToken.None));

        Assert.Equal("file_filter takes file names such as *.cs or -*Tests.cs, not paths; narrow the folder instead: src/*.cs", refusal);
    }

    [Fact]
    public async Task SearchText_FileFilterWithAFile_IsRefused() {
        var file = _tree.AddFile(@"root\x.cs", "text");

        var refusal = await RefusalAsync(_service.SearchTextAsync(Text("text", file, "*.cs"), CancellationToken.None));

        Assert.Equal("folder is a file, so file_filter must be empty: *.cs", refusal);
    }

    [Theory]
    [InlineData("src/x")]
    [InlineData(@"src\x")]
    [InlineData("x;y")]
    [InlineData("?.cs")]
    [InlineData("*.{cs,md}")]
    public async Task SearchFiles_PatternWithAPath_IsRefused(string pattern) {
        var refusal = await RefusalAsync(_service.SearchFilesAsync(Files(pattern, _root), CancellationToken.None));

        Assert.Equal($"pattern takes one file name or a glob such as *Tests.cs, not a path; narrow the folder instead: {pattern}", refusal);
    }

    [Theory]
    [InlineData(-32001, "Search pattern is too short", "Search pattern is too short")]
    [InlineData(-32603, "it broke", "the indexer failed: it broke")]
    public async Task SearchText_ServerAnswersWithAnError_PassesTheMessageOn(int code, string message, string expected) {
        var search = _service.SearchTextAsync(Text("text", _root, null), CancellationToken.None);
        var child = await LoadedChildAsync();

        child.RespondError(await child.NextRequestAsync(), code, message);

        Assert.Equal(expected, await RefusalAsync(search));
    }

    [Fact]
    public async Task SearchText_FilesChangeInEveryRun_AnswerSaysSo() {
        _tree.AddFile(@"root\x.cs", "text\n");
        var search = _service.SearchTextAsync(Text("text", _root, null), CancellationToken.None);
        var child = await LoadedChildAsync();

        for (var run = 1; run <= 3; run++) {
            var request = await child.NextRequestAsync();
            child.Notify(ProtocolMethods.IndexLoading);
            child.Notify(ProtocolMethods.IndexLoaded, 1);
            child.Respond(request, Found(_root, "x.cs"));
        }

        var lines = (await Hang.Guarded(search, "the answer")).Split('\n');
        Assert.Equal($"1 matching line in 1 file, 1 file searched under {_root}", lines[0]);
        Assert.Equal("Files changed while this search ran, so some may be missing.", lines[^2]);
    }

    [Fact]
    public async Task SearchText_FilesNoLongerMatchOrExist_AreListed() {
        var changed = _tree.AddFile(@"root\changed.cs", "something else\n");
        var search = _service.SearchTextAsync(Text("text", _root, null), CancellationToken.None);
        var child = await LoadedChildAsync();

        child.Respond(await child.NextRequestAsync(), Found(_root, "changed.cs", "gone.cs"));

        var lines = (await Hang.Guarded(search, "the answer")).Split('\n');
        Assert.Equal($"0 matching lines in 0 files, 2 files searched under {_root}", lines[0]);
        Assert.Equal($"Changed since it was indexed, no match now: {changed}", lines[1]);
        Assert.Equal($"Could not read: {Path.Combine(_root, "gone.cs")}", lines[2]);
        Assert.StartsWith("Index updated ", lines[3], StringComparison.Ordinal);
        Assert.Equal(4, lines.Length);
    }

    [Theory]
    [InlineData(1, "1 file matches only across a line end, or changed since it was indexed; no lines are shown for it.")]
    [InlineData(2, "2 files match only across a line end, or changed since they were indexed; no lines are shown for them.")]
    public async Task SearchText_RegexHitsWithoutALine_AreCounted(int count, string expected) {
        string[] files = [.. Enumerable.Range(1, count).Select(number => $"{number}.cs")];
        foreach (var file in files) {
            _tree.AddFile($@"root\{file}", "te\nxt\n");
        }
        var search = _service.SearchTextAsync(Text(@"te\s*xt", _root, null) with { Regex = true }, CancellationToken.None);
        var child = await LoadedChildAsync();

        child.Respond(await child.NextRequestAsync(), Found(_root, files));

        var lines = (await Hang.Guarded(search, "the answer")).Split('\n');
        Assert.Equal(expected, lines[1]);
        Assert.StartsWith("Index updated ", lines[2], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("text", "First 1 matching line, more exist; narrow the folder or the file filter. 2 files searched under ")]
    [InlineData("none", "No matching line in the first 2 files, more exist; narrow the folder or the file filter. 2 files searched under ")]
    public async Task SearchText_StillCutWhenAskedAgain_SaysSo(string text, string expected) {
        _tree.AddFile(@"root\1.cs", "none\n");
        _tree.AddFile(@"root\2.cs", text + "\n");
        var search = _service.SearchTextAsync(Text("text", _root, null), CancellationToken.None);
        var child = await LoadedChildAsync();

        foreach (var cap in (int[])[11, 100_000]) {
            var request = await child.NextRequestAsync();
            Assert.Equal(cap, request.Parameters.GetProperty("maxResults").GetInt32());
            var found = Found(_root, "1.cs", "2.cs");
            found.HitCount = cap;
            child.Respond(request, found);
        }

        var lines = (await Hang.Guarded(search, "the answer")).Split('\n');
        Assert.Equal(expected + _root, lines[0]);
    }

    [Fact]
    public async Task SearchText_WholeWordWithRegex_IsRefusedWithoutStartingTheIndexer() {
        var request = Text("text", _root, null) with { WholeWord = true, Regex = true };

        var refusal = await RefusalAsync(_service.SearchTextAsync(request, CancellationToken.None));

        Assert.Equal(@"whole_word works with plain text only; in a regex, write \b on both sides", refusal);
        Assert.Equal(IndexProcessState.Stopped, _host.Status.State);
    }

    [Fact]
    public async Task SearchText_LinkToASecretsFile_IsLeftOut() {
        var secret = _tree.AddFile(@"root\.env", "text\n");
        var link = Path.Combine(_root, "settings.txt");
        try {
            File.CreateSymbolicLink(link, secret);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            Assert.Skip($"this machine refuses to create a symbolic link: {ex.Message}");
        }
        var search = _service.SearchTextAsync(Text("text", _root, null), CancellationToken.None);
        var child = await LoadedChildAsync();

        child.Respond(await child.NextRequestAsync(), Found(_root, "settings.txt"));

        var lines = (await Hang.Guarded(search, "the answer")).Split('\n');
        Assert.Equal($"0 matching lines in 0 files, 1 file searched under {_root}", lines[0]);
        Assert.StartsWith("Index updated ", lines[1], StringComparison.Ordinal);
        Assert.Equal([SecretNames.Note], lines[2..]);
    }

    [Fact]
    public async Task SearchText_RestartBringsAnOuterRoot_WaitingSearchFindsItsFiles() {
        var file = _tree.AddFile(@"root\src\x.cs", "text\n");
        var outer = _tree.AddProject("");
        var search = _service.SearchTextAsync(Text("text", Path.Combine(_root, "src"), null), CancellationToken.None);
        await Hang.Guarded(_started.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask(), "the first child to be started");

        await File.WriteAllTextAsync(_registryFile, System.Text.Json.JsonSerializer.Serialize(new[] { outer }), CancellationToken.None);
        var ensured = _roots.EnsureIndexedAsync(outer, CancellationToken.None);
        var child = await LoadedChildAsync(outer);
        var request = await child.NextRequestAsync();
        var pattern = request.Parameters.GetProperty("query").GetProperty("filePathPattern").GetString();
        Assert.StartsWith("/root/src/;", pattern, StringComparison.Ordinal);
        child.Respond(request, Found(outer, @"root\src\x.cs"));

        var answer = await Hang.Guarded(search, "the answer");
        Assert.Contains($"{file}\n1:1: text\n", answer, StringComparison.Ordinal);
        Assert.Equal($"{outer} is indexed and ready to search.", await Hang.Guarded(ensured, "the outer root to be indexed"));
    }

    [Theory]
    [InlineData("linked")]
    [InlineData(@"linked\inside")]
    public async Task Search_FolderBehindALink_IsRefused(string relativePath) {
        var target = _tree.AddFolder("target");
        _tree.AddFolder(@"target\inside");
        // A junction, as creating one needs no rights.
        string[] arguments = ["/c", "mklink", "/J", Path.Combine(_root, "linked"), target];
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", arguments) { CreateNoWindow = true, RedirectStandardOutput = true });
        Assert.NotNull(process);
        await Hang.Guarded(process.WaitForExitAsync(CancellationToken.None), "the junction to be created");
        Assert.Equal(0, process.ExitCode);
        var folder = Path.Combine(_root, relativePath);

        try {
            await AssertRefusedAsync(folder, $"{folder} is a linked folder, which the index does not follow; use rg");
        } finally {
            // Deleting the tree with the junction still in it is denied.
            Directory.Delete(Path.Combine(_root, "linked"));
        }
    }

    [Fact]
    public async Task SearchText_SecretsFile_IsRefused() {
        var file = _tree.AddFile(@"root\.env", "text");

        Assert.Equal(SecretNames.Note, await RefusalAsync(_service.SearchTextAsync(Text("text", file, null), CancellationToken.None)));
    }

    [Fact]
    public async Task Search_RegexWithLookahead_IsRefusedWithoutStartingTheIndexer() {
        var text = Text("a(?=b)", _root, null) with { Regex = true };
        var files = Files("a(?=b)", _root) with { Regex = true };

        var refusal = await RefusalAsync(_service.SearchTextAsync(text, CancellationToken.None));
        Assert.Contains("NonBacktracking", refusal, StringComparison.Ordinal);
        Assert.Equal(refusal, await RefusalAsync(_service.SearchFilesAsync(files, CancellationToken.None)));
        Assert.Equal(IndexProcessState.Stopped, _host.Status.State);
    }

    [Theory]
    [InlineData(".env", true)]
    [InlineData("env", true)]
    [InlineData("server.key", true)]
    [InlineData("*", true)]
    [InlineData("*.json", true)]
    [InlineData("*.cs", false)]
    [InlineData("Program", false)]
    public void SecretNames_CanBeFoundBy(string pattern, bool expected) {
        Assert.Equal(expected, SecretNames.CanBeFoundBy(pattern));
    }

    [Fact]
    public async Task DescribeStatus_NamesEachRootWithItsStateAndTheLogFile() {
        var gone = _tree.AddProject("gone");
        await File.WriteAllTextAsync(_registryFile, System.Text.Json.JsonSerializer.Serialize(new[] { _root, gone }), CancellationToken.None);
        File.Delete(Path.Combine(gone, TestTree.ProjectFile));

        var lines = _roots.DescribeStatus().Split('\n');

        Assert.Contains($"Root: {_root} (indexed)", lines);
        Assert.Contains($"Root: {gone} (missing)", lines);
        Assert.Contains("Log file: daemon.log", lines);
        Assert.Contains("Last exit code: none", lines);
        Assert.Contains("Last index update: none yet", lines);
    }

    private static TextSearchRequest Text(string pattern, string folder, string? fileFilter) {
        return new TextSearchRequest(pattern, folder, fileFilter, MatchCase: false, WholeWord: false, Regex: false, MaxResults: 10);
    }

    private static FileSearchRequest Files(string pattern, string folder) {
        return new FileSearchRequest(pattern, folder, MatchCase: false, Regex: false, MaxResults: 10);
    }

    private async Task AssertRefusedAsync(string folder, string expected) {
        Assert.Equal(expected, await RefusalAsync(_service.SearchTextAsync(Text("text", folder, null), CancellationToken.None)));
        Assert.Equal(expected, await RefusalAsync(_service.SearchFilesAsync(Files("text", folder), CancellationToken.None)));
        Assert.Equal(IndexProcessState.Stopped, _host.Status.State);
    }

    private static async Task<string> RefusalAsync(Task<string> search) {
        return (await Assert.ThrowsAsync<IndexUnavailableException>(() => Hang.Guarded(search, "the refusal"))).Message;
    }

    private static SearchCodeResult Found(string root, params string[] files) {
        var matches = files.Select(file => new FileMatches { RelativePath = file, Matches = [new TextSpan()] });
        return new SearchCodeResult {
            HitCount = files.Length,
            SearchedFileCount = files.Length,
            Projects = [new ProjectMatches { RootPath = root, Files = [.. matches] }],
        };
    }

    private Task<FakeChild> LoadedChildAsync() {
        return LoadedChildAsync(_root);
    }

    private async Task<FakeChild> LoadedChildAsync(string root) {
        var child = await Hang.Guarded(_started.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask(), "a child to be started");
        child.LoadTree(1, root);
        return child;
    }

    private FakeChild StartChild() {
        var child = new FakeChild("child", new ConcurrentQueue<string>());
        _started.Writer.TryWrite(child);
        return child;
    }
}
