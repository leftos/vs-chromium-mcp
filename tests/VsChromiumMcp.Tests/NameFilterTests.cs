using VsChromium.Protocol.Generated;
using VsChromiumMcp.Index;

namespace VsChromiumMcp.Tests;

public sealed class NameFilterTests : IDisposable {
    private static readonly string[] Names =
    [
        ".env", ".env.local", "my.env.cs", "k.pem", "k.pem.txt", "tests", "tests.cs", "LICENSE", "LICENSES",
    ];

    private readonly TestTree _tree = new();

    public void Dispose() {
        _tree.Dispose();
    }

    [Theory]
    [InlineData(null, "my.env.cs, k.pem.txt, tests, tests.cs, LICENSE, LICENSES")]
    [InlineData("license", "LICENSE")]
    [InlineData("LICENSE*;tests", "tests, LICENSE, LICENSES")]
    [InlineData("-tests", "my.env.cs, k.pem.txt, tests.cs, LICENSE, LICENSES")]
    [InlineData("*.cs;-TESTS*", "my.env.cs")]
    [InlineData("*.pem;.env", "")]
    public void Allows_Name(string? fileFilter, string expected) {
        var filter = new NameFilter(FileFilter.Parse(fileFilter));

        Assert.Equal(expected, string.Join(", ", Names.Where(name => filter.Allows($@"tests\{name}"))));
    }

    [Theory]
    [Trait("Category", "RealServer")]
    [InlineData(@"{0}")]
    [InlineData(@"{0}\kept.txt")]
    [InlineData(@"{0}\{0}")]
    public async Task Allows_FilesOfTheRealServer_NoneIsMissingFromItsAnswer(string layout) {
        var root = _tree.AddProject("root");
        string[] files = [.. Names.Select(name => string.Format(null, layout, name)).SelectMany(file => new[] { file, $@"sub\{file}" })];
        foreach (var file in files) {
            _tree.AddFile($@"root\{file}", "acorn\n");
        }
        await using var index = new RealIndex(_tree, root);

        foreach (var folder in (string[])["", "sub"]) {
            var scope = new SearchScope(root, folder, IsFile: false);
            foreach (var text in (string?[])[null, "-tests", "LICENSE", "*.cs;-tests*", "-*.txt;-LICENSE"]) {
                var filter = FileFilter.Parse(text);
                await AssertNoneMissingAsync(FolderPattern.ForText(scope, filter), filter);
            }
            foreach (var name in (string[])["LICENSE", "tests*", ".env", "*"]) {
                await AssertNoneMissingAsync(FolderPattern.ForFiles(scope, name), FileFilter.ForName(name));
            }

            async Task AssertNoneMissingAsync(string pattern, FileFilter filter) {
                var query = new SearchParams { Query = new SearchQuery { Text = pattern }, MaxResults = 1000 };
                var answer = await index.RunUnitAsync(client => client.SearchPathsAsync(query));
                var found = answer.Projects.SelectMany(project => project.RelativePaths);
                var names = new NameFilter(filter);
                Assert.Empty(files.Where(file => scope.Covers(file) && names.Allows(file)).Except(found));
            }
        }
    }
}
