using System.Text;
using VsChromiumMcp.Index;

namespace VsChromiumMcp.Tests;

public sealed class LineSearchTests : IDisposable {
    private readonly TestTree _tree = new();

    public void Dispose() {
        _tree.Dispose();
    }

    [Theory]
    [InlineData("utf-8", false)]
    [InlineData("utf-8", true)]
    [InlineData("utf-16", true)]
    [InlineData("utf-16BE", true)]
    public async Task RunAsync_Encoding_IsReadByItsMark(string name, bool withMark) {
        Encoding encoding = name == "utf-8" ? new UTF8Encoding(withMark) : new UnicodeEncoding(name == "utf-16BE", withMark);
        var file = _tree.AddFile("a.txt", "é needle\r\nother\r\n  the needle", encoding);

        var lines = (await SearchAsync(10, file)).Files[0].Lines;

        Assert.Equal([new MatchingLine(1, 3, "é needle"), new MatchingLine(3, 7, "the needle")], lines);
    }

    [Fact]
    public async Task RunAsync_InvalidBytesAndLoneCarriageReturn_KeepTheLineNumbers() {
        var file = _tree.PathOf("a.txt");
        await File.WriteAllBytesAsync(file, [0xFF, (byte)'a', (byte)'\r', (byte)'b', (byte)'\n', .. "needle"u8], CancellationToken.None);

        var lines = (await SearchAsync(10, file)).Files[0].Lines;

        Assert.Equal([new MatchingLine(2, 1, "needle")], lines);
    }

    [Fact]
    public async Task RunAsync_LineLongerThanTheReadBuffer_IsShownAroundTheMatch() {
        var file = _tree.AddFile("a.txt", new string('x', 50_000) + "needle" + new string('y', 1_000) + "\nneedle\n");

        var lines = (await SearchAsync(10, file)).Files[0].Lines;

        Assert.Equal(new MatchingLine(1, 50_001, new string('x', 100) + "needle" + new string('y', 194)), lines[0]);
        Assert.Equal(new MatchingLine(2, 1, "needle"), lines[1]);
    }

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(2, 2, true)]
    [InlineData(3, 3, true)]
    [InlineData(4, 4, false)]
    public async Task RunAsync_MoreLinesThanWanted_IsCut(int maxLines, int expected, bool isCut) {
        var first = _tree.AddFile("a.txt", "needle\nneedle\n");
        var second = _tree.AddFile("b.txt", "needle\nneedle\n");

        var found = await SearchAsync(maxLines, first, second);

        Assert.Equal(expected, found.Files.Sum(file => file.Lines.Count));
        Assert.Equal(isCut, found.IsCut);
    }

    [Theory]
    [InlineData(1, 0, true)]
    [InlineData(2, 1, true)]
    [InlineData(3, 2, false)]
    public async Task RunAsync_MoreFilesThanMayBeRead_IsCut(int maxFiles, int expected, bool isCut) {
        string[] files = [_tree.AddFile("a.txt", "none\n"), _tree.AddFile("b.txt", "needle\n"), _tree.AddFile("c.txt", "needle\n")];

        var found = await Search(maxLines: 10, maxFiles, files);

        Assert.Equal(files[..maxFiles], found.Files.Select(file => file.Path));
        Assert.Equal((expected, isCut), (found.LineCount, found.IsCut));
    }

    private static Task<SearchedFiles> SearchAsync(int maxLines, params string[] files) {
        return Search(maxLines, maxFiles: 100, files);
    }

    private static Task<SearchedFiles> Search(int maxLines, int maxFiles, string[] files) {
        var search = new LineSearch(new LineMatcher("needle", isRegex: false, matchCase: false, wholeWord: false), maxLines, maxFiles);
        return Hang.Guarded(search.RunAsync(files, CancellationToken.None), "the files to be read");
    }
}
