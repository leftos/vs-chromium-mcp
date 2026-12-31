using VsChromiumMcp.Index;
using VsChromiumMcp.Shared;

namespace VsChromiumMcp.Tests;

/// <summary>Searches of a whole root on the real server, where a pattern also matches the folders at the top.</summary>
[Trait("Category", "RealServer")]
public sealed class RootSearchTests : IDisposable {
    private const string Folders = ".env/inside.txt, LICENSE/extra.txt, LICENSES/LICENSE, tests/kept.txt";
    private const string Files = ".env, LICENSE, LICENSES/LICENSE, tests";

    private readonly TestTree _tree = new();
    private readonly string _root;

    public RootSearchTests() {
        _root = _tree.AddProject("root");
    }

    public void Dispose() {
        _tree.Dispose();
    }

    [Theory]
    [InlineData(Folders, null, Folders)]
    [InlineData(Folders, "-tests", Folders)]
    [InlineData(Folders, "LICENSE", "LICENSES/LICENSE")]
    [InlineData(Files, null, "LICENSE, LICENSES/LICENSE, tests")]
    [InlineData(Files, "-tests", "LICENSE, LICENSES/LICENSE")]
    [InlineData(Files, "LICENSE", "LICENSE, LICENSES/LICENSE")]
    public async Task SearchText_Root_CountsFilesByTheirOwnName(string files, string? fileFilter, string expected) {
        await using var index = Index(files);
        var request = new TextSearchRequest("acorn", _root, fileFilter, MatchCase: false, WholeWord: false, Regex: false, 200);

        var answer = await Hang.Guarded(index.Service.SearchTextAsync(request, CancellationToken.None), "the search");

        Assert.Equal(expected, FilesOf(answer));
    }

    [Theory]
    [InlineData(Folders, "LICENSE", "LICENSES/LICENSE")]
    [InlineData(Folders, "inside*", ".env/inside.txt")]
    [InlineData(Folders, "kept", "tests/kept.txt")]
    [InlineData(Folders, "tests", "")]
    [InlineData(Folders, ".env", "")]
    [InlineData(Files, "LICENSE", "LICENSE, LICENSES/LICENSE")]
    [InlineData(Files, "tests", "tests")]
    [InlineData(Files, ".env", "")]
    public async Task SearchFiles_Root_CountsFilesByTheirOwnName(string files, string pattern, string expected) {
        await using var index = Index(files);

        Assert.Equal(expected, await SearchFilesAsync(index, pattern));
    }

    [Fact]
    public async Task SearchText_CapUsedUpByMatchesAcrossLines_StillFindsTheLine() {
        for (var number = 1; number <= 300; number++) {
            _tree.AddFile($"root/many{number}.cs", "void Other(int a)\n{\n}\n");
        }
        await using var index = Index("");
        var file = _tree.AddFile("root/one.cs", "void Hit(int a) {\n}\n");
        var request = new TextSearchRequest(@"\)\s*\{", _root, null, MatchCase: false, WholeWord: false, Regex: true, 200);

        var answer = await Hang.Guarded(index.Service.SearchTextAsync(request, CancellationToken.None), "the search");

        var lines = answer.Split('\n');
        Assert.StartsWith("1 matching line in 1 file, ", lines[0], StringComparison.Ordinal);
        Assert.Equal([file, "1:15: void Hit(int a) {", ""], lines[1..4]);
        Assert.Equal("300 files match only across a line end, or changed since they were indexed; no lines are shown for them.", lines[4]);
    }

    private RealIndex Index(string files) {
        foreach (var file in files.Split(", ", StringSplitOptions.RemoveEmptyEntries)) {
            _tree.AddFile($"root/{file}", "acorn\n");
        }
        return new RealIndex(_tree, _root);
    }

    private async Task<string> SearchFilesAsync(RealIndex index, string pattern) {
        var request = new FileSearchRequest(pattern, _root, MatchCase: false, Regex: false, MaxResults: 200);
        return FilesOf(await Hang.Guarded(index.Service.SearchFilesAsync(request, CancellationToken.None), "the file search"));
    }

    private string FilesOf(string answer) {
        var paths = answer.Split('\n')[1..].Where(line => line.StartsWith(_root + '\\', StringComparison.Ordinal));
        return string.Join(", ", paths.Select(path => path[(_root.Length + 1)..].Replace('\\', '/')).Order(StringComparer.Ordinal));
    }
}
