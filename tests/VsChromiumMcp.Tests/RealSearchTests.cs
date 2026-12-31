using System.Globalization;
using VsChromiumMcp.Index;
using VsChromiumMcp.Shared;

namespace VsChromiumMcp.Tests;

[Trait("Category", "RealServer")]
public sealed class RealSearchTests(IndexedTreeFixture tree) : IClassFixture<IndexedTreeFixture> {
    private const string SourcesOfA =
        "Foo.cs, FooBar.cs, b/Foo.cs, b/c/z.cs, b/environment.cs, b/my.env.cs, b/y.cs, mid_rsa.cs, tests/t.cs, u16.cs, we ird#1/[q].cs, x.cs";

    [Theory]
    [InlineData("a", null, SourcesOfA + ", k.pem.txt, x.md")]
    [InlineData("a", "*.cs", SourcesOfA)]
    [InlineData("a", "*.md;*.txt", "k.pem.txt, x.md")]
    [InlineData("a", "Foo.cs", "Foo.cs, b/Foo.cs")]
    [InlineData("a", "*.cs;-x.cs;-*Foo*", "b/c/z.cs, b/environment.cs, b/my.env.cs, b/y.cs, mid_rsa.cs, tests/t.cs, u16.cs, we ird#1/[q].cs")]
    [InlineData("a", "-*.cs", "k.pem.txt, x.md")]
    [InlineData("a/b", null, "Foo.cs, c/z.cs, environment.cs, my.env.cs, y.cs")]
    [InlineData("A/B", null, "Foo.cs, c/z.cs, environment.cs, my.env.cs, y.cs")]
    [InlineData("a/we ird#1", null, "[q].cs")]
    [InlineData("a+b", null, "p.cs")]
    public async Task SearchText_Folder_FindsOnlyItsFiles(string folder, string? fileFilter, string expected) {
        var answer = await SearchTextAsync("needle", folder, fileFilter);

        Assert.Equal(Split(expected), FilesUnder(folder, answer));
    }

    [Theory]
    [InlineData(null, "top.cs, ab/n.cs, a+b/p.cs, a/k.pem.txt, a/x.md")]
    [InlineData("*.cs", "top.cs, ab/n.cs, a+b/p.cs")]
    public async Task SearchText_Root_FindsFilesAtEveryDepth(string? fileFilter, string expectedOutsideSources) {
        var answer = await SearchTextAsync("needle", "", fileFilter);

        var expected = Split(expectedOutsideSources).Concat(Split(SourcesOfA).Select(file => $"a/{file}"));
        Assert.Equal(expected.Order(StringComparer.Ordinal), FilesUnder("", answer));
    }

    [Theory]
    [InlineData("names", "-tests", ".env/inside.txt, LICENSES/LICENSE, sub/LICENSES/LICENSE, tests/kept.txt")]
    [InlineData("names", null, ".env/inside.txt, LICENSES/LICENSE, sub/LICENSES/LICENSE, tests/kept.txt")]
    [InlineData("names", "LICENSE", "LICENSES/LICENSE, sub/LICENSES/LICENSE")]
    [InlineData("names/sub", "LICENSE", "LICENSES/LICENSE")]
    [InlineData("names/LICENSES", "LICENSE", "LICENSE")]
    [InlineData("", "-tests", "LICENSES/LICENSE, names/.env/inside.txt, names/LICENSES/LICENSE, names/sub/LICENSES/LICENSE, names/tests/kept.txt")]
    [InlineData("", "LICENSE", "LICENSES/LICENSE, names/LICENSES/LICENSE, names/sub/LICENSES/LICENSE")]
    public async Task SearchText_FolderNamedLikeAPattern_KeepsItsFiles(string folder, string? fileFilter, string expected) {
        var answer = await SearchTextAsync("acorn", folder, fileFilter);

        Assert.Equal(Split(expected), FilesUnder(folder, answer));
    }

    [Theory]
    [InlineData("rsa", true, true)]
    [InlineData(".env", false, true)]
    [InlineData("Foo", false, false)]
    [InlineData("Foo", true, false)]
    public async Task SearchFiles_SecretsNames_AnswerEndsWithTheNote(string pattern, bool regex, bool expected) {
        var request = new FileSearchRequest(pattern, FullPath("a"), MatchCase: false, regex, MaxResults: 200);

        var answer = await Hang.Guarded(tree.Service.SearchFilesAsync(request, CancellationToken.None), "the file search");

        Assert.Equal(expected, answer.EndsWith("\n" + SecretNames.Note, StringComparison.Ordinal));
    }

    [Fact]
    public async Task SearchText_File_FindsOnlyThatFile() {
        var answer = await SearchTextAsync("needle", "a/Foo.cs", null);

        Assert.Equal(["a/Foo.cs"], FilesUnder("", answer));
    }

    [Theory]
    [InlineData("a", "Foo", false, "Foo.cs, FooBar.cs, b/Foo.cs")]
    [InlineData("a", "foo", false, "Foo.cs, FooBar.cs, b/Foo.cs")]
    [InlineData("a", "Foo*.cs", false, "Foo.cs, FooBar.cs, b/Foo.cs")]
    [InlineData("a", "Foo.*", false, "Foo.cs, b/Foo.cs")]
    [InlineData("a", "lock", false, "dep.lock")]
    [InlineData("a", @"^b\\.*Foo", true, "b/Foo.cs")]
    [InlineData("a/b", @"^c\\z", true, "c/z.cs")]
    [InlineData("a/b", @"^b\\", true, "")]
    [InlineData("", @"^a\\[a-z]\\Foo", true, "a/b/Foo.cs")]
    [InlineData("", @"^top\.cs$", true, "top.cs")]
    [InlineData("names/sub", "LICENSE", false, "LICENSES/LICENSE")]
    [InlineData("names", "LICENSE", false, "LICENSES/LICENSE, sub/LICENSES/LICENSE")]
    [InlineData("names", "inside*", false, ".env/inside.txt")]
    [InlineData("a/b", "Foo", true, "Foo.cs")]
    [InlineData("a", "rsa", false, "mid_rsa.cs")]
    [InlineData("a", "rsa", true, "mid_rsa.cs")]
    [InlineData("", "n.cs", false, "a/u16n.cs, ab/n.cs")]
    [InlineData("", "t*.cs", false, "a/tests/t.cs, text/twice.cs, top.cs")]
    public async Task SearchFiles_Folder_FindsOnlyItsFiles(string folder, string pattern, bool regex, string expected) {
        var request = new FileSearchRequest(pattern, FullPath(folder), MatchCase: false, regex, MaxResults: 200);

        var answer = await Hang.Guarded(tree.Service.SearchFilesAsync(request, CancellationToken.None), "the file search");

        Assert.Equal(Split(expected), FilesUnder(folder, answer));
    }

    [Theory]
    [InlineData("Foo", "Foo.cs, FooBar.cs, b/Foo.cs")]
    [InlineData("foo", "")]
    public async Task SearchFiles_MatchCase_FolderInAnotherLetterCaseIsStillFound(string pattern, string expected) {
        var request = new FileSearchRequest(pattern, FullPath("A"), MatchCase: true, Regex: false, MaxResults: 200);

        var answer = await Hang.Guarded(tree.Service.SearchFilesAsync(request, CancellationToken.None), "the file search");

        Assert.Equal(Split(expected), FilesUnder("a", answer));
    }

    [Fact]
    public async Task SearchFiles_MoreThanMaxResults_SaysSo() {
        var request = new FileSearchRequest("*.cs", FullPath("a"), MatchCase: false, Regex: false, MaxResults: 3);

        var answer = await Hang.Guarded(tree.Service.SearchFilesAsync(request, CancellationToken.None), "the file search");

        Assert.StartsWith($"First 3 files under {FullPath("a")}, more exist;", answer, StringComparison.Ordinal);
        Assert.Equal(3, FilesUnder("a", answer).Count);
    }

    [Theory]
    [InlineData("int*", "2:3: int* p;")]
    [InlineData("a**b", "4:1: a**b")]
    [InlineData("**", "4:2: a**b")]
    public async Task SearchText_TextWithAsterisks_IsFoundLiterally(string pattern, string expected) {
        var answer = await SearchTextAsync(pattern, "text", null);

        Assert.Equal(
            [$"1 matching line in 1 file, 2 files searched under {FullPath("text")}", FullPath("text/stars.cs"), expected, ""],
            answer.Split('\n')[..4]
        );
    }

    [Fact]
    public async Task SearchText_TwoMatchesOnOneLine_PrintsTheLineOnce() {
        var answer = await SearchTextAsync("twice", "text", null);

        var lines = answer.Split('\n');
        Assert.Equal($"1 matching line in 1 file, 2 files searched under {FullPath("text")}", lines[0]);
        Assert.Equal([FullPath("text/twice.cs"), "2:3: twice and twice", ""], lines[1..4]);
        Assert.Equal(5, lines.Length);
        Assert.StartsWith("Index updated ", lines[4], StringComparison.Ordinal);
    }

    [Fact]
    public async Task SearchText_LastLine_GivesTheTimeOfTheIndex() {
        var answer = await SearchTextAsync("needle", "a+b", null);

        var time = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        var expected = $"Index updated {time}. Files written in the 30 s before that, or since, may be missing; use rg for those.";
        Assert.Equal(expected, answer.Split('\n')[^1]);
    }

    [Theory]
    [InlineData(3, "First 3 matching lines, more exist; narrow the folder or the file filter. ", 3)]
    [InlineData(5, "5 matching lines in 5 files, 5 files searched under ", 5)]
    public async Task SearchText_MaxResults_CutAnswerSaysSo(int maxResults, string firstLine, int fileCount) {
        var request = new TextSearchRequest("needle", FullPath("a/b"), null, MatchCase: false, WholeWord: false, Regex: false, maxResults);

        var answer = await Hang.Guarded(tree.Service.SearchTextAsync(request, CancellationToken.None), "the search");

        Assert.StartsWith(firstLine, answer, StringComparison.Ordinal);
        Assert.Equal(fileCount, FilesUnder("a/b", answer).Count);
    }

    [Theory]
    [InlineData("locks")]
    [InlineData("build")]
    public async Task SearchText_FolderWithoutSearchableFiles_IsRefused(string folder) {
        var error = await Assert.ThrowsAsync<IndexUnavailableException>(() => SearchTextAsync("needle", folder, null));

        var config = Path.Combine(tree.Root, TestTree.ProjectFile);
        Assert.Equal($"no indexed file matches under {FullPath(folder)} (excluded by {config}, or empty); use rg", error.Message);
    }

    [Fact]
    public async Task SearchFiles_ExcludedFolder_IsRefused() {
        var request = new FileSearchRequest("out", FullPath("build"), MatchCase: false, Regex: false, MaxResults: 200);

        var error = await Assert.ThrowsAsync<IndexUnavailableException>(
            () => Hang.Guarded(tree.Service.SearchFilesAsync(request, CancellationToken.None), "the refusal")
        );

        Assert.StartsWith($"no indexed file matches under {FullPath("build")} ", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SearchText_NothingFound_CountsTheFilesNotTextSearched() {
        var answer = await SearchTextAsync("nowhere to be found", "a", null);

        var lines = answer.Split('\n');
        // The one excluded by name is dep.lock; the binary one is the UTF-16 file without a byte order mark.
        var config = Path.Combine(tree.Root, TestTree.ProjectFile);
        Assert.StartsWith("0 matching lines in 0 files, ", lines[0], StringComparison.Ordinal);
        Assert.Equal($"2 of 22 files here are not text-searched: binary, or excluded by {config}", lines[1]);
    }

    [Fact]
    public async Task Search_TwoRoots_AnswersOnlyFromTheRootOfTheFolder() {
        using var files = new TestTree();
        var first = files.AddProject("first");
        var second = files.AddProject("second");
        for (var number = 1; number <= 20; number++) {
            files.AddFile($"first/src/many{number}.cs", "needle\n");
        }
        files.AddFile("second/src/one.cs", "needle\n");
        files.AddFile("second/other/two.cs", "needle\n");
        await using var index = new RealIndex(files, first, second);
        var src = Path.Combine(second, "src");

        var text = new TextSearchRequest("needle", src, null, MatchCase: false, WholeWord: false, Regex: false, MaxResults: 2);
        var textAnswer = await Hang.Guarded(index.Service.SearchTextAsync(text, CancellationToken.None), "the text search");
        var names = new FileSearchRequest(".cs", src, MatchCase: false, Regex: false, MaxResults: 2);
        var namesAnswer = await Hang.Guarded(index.Service.SearchFilesAsync(names, CancellationToken.None), "the file search");

        Assert.StartsWith($"1 matching line in 1 file, 1 file searched under {src}\n{src}\\one.cs\n", textAnswer, StringComparison.Ordinal);
        Assert.StartsWith($"1 file found under {src}\n{src}\\one.cs\n", namesAnswer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SearchText_TwoRoots_FolderWithoutTextIsRefused() {
        using var files = new TestTree();
        var first = files.AddProject("first");
        var second = files.AddProject("second");
        files.AddFile("first/src/one.cs", "needle\n");
        files.AddFile("second/src/binary.cs", "needle\n", new System.Text.UnicodeEncoding(bigEndian: false, byteOrderMark: false));
        await using var index = new RealIndex(files, first, second);
        var src = Path.Combine(second, "src");
        var request = new TextSearchRequest("needle", src, null, MatchCase: false, WholeWord: false, Regex: false, MaxResults: 10);

        var error = await Assert.ThrowsAsync<IndexUnavailableException>(
            () => Hang.Guarded(index.Service.SearchTextAsync(request, CancellationToken.None), "the refusal")
        );

        Assert.StartsWith($"no indexed file matches under {src} ", error.Message, StringComparison.Ordinal);
    }

    private Task<string> SearchTextAsync(string pattern, string folder, string? fileFilter) {
        var request = new TextSearchRequest(pattern, FullPath(folder), fileFilter, MatchCase: false, WholeWord: false, Regex: false, 200);
        return Hang.Guarded(tree.Service.SearchTextAsync(request, CancellationToken.None), "the search");
    }

    private string FullPath(string relativePath) {
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(tree.Root, relativePath)));
    }

    // Every path of the answer, so one outside the folder fails the test.
    private List<string> FilesUnder(string folder, string answer) {
        var prefix = FullPath(folder) + '\\';
        var paths = answer.Split('\n')[1..].Where(line => line.StartsWith(tree.Root, StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.All(paths, path => Assert.StartsWith(prefix, path, StringComparison.OrdinalIgnoreCase));
        return [.. paths.Select(path => path[prefix.Length..].Replace('\\', '/')).Order(StringComparer.Ordinal)];
    }

    private static IEnumerable<string> Split(string files) {
        return files.Split(", ", StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal);
    }
}
