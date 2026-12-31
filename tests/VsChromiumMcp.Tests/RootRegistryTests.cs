using System.Text.Json;
using VsChromiumMcp.Index;

namespace VsChromiumMcp.Tests;

public sealed class RootRegistryTests : IDisposable {
    private readonly TestTree _tree = new();
    private readonly string _file;
    private readonly RootRegistry _registry;

    public RootRegistryTests() {
        _file = Path.Combine(_tree.AddFolder("home"), "projects.json");
        _registry = new RootRegistry(_tree.PathOf("home"));
    }

    public void Dispose() {
        _tree.Dispose();
    }

    [Fact]
    public void Register_NestedProjectFiles_OutermostAncestorWins() {
        var outer = _tree.AddProject("outer");
        _tree.AddProject(@"outer\inner");
        var folder = _tree.AddFolder(@"outer\inner\src");

        Assert.Equal(outer, _registry.Register(folder));

        Assert.Equal([outer], _registry.Present());
        Assert.Equal(outer, _registry.Find(folder));
    }

    [Fact]
    public void Register_PathUnderRegisteredRoot_AnswersWithThatRoot() {
        var inner = _tree.AddProject(@"outer\inner");
        _registry.Register(inner);
        _tree.AddProject("outer");

        Assert.Equal(inner, _registry.Register(_tree.AddFolder(@"outer\inner\src")));

        Assert.Equal([inner], _registry.Present());
    }

    [Fact]
    public void Register_OuterRoot_DropsTheEntriesInsideIt() {
        var inner = _tree.AddProject(@"outer\inner");
        var beside = _tree.AddProject("outer2");
        _registry.Register(inner);
        _registry.Register(beside);
        var outer = _tree.AddProject("outer");

        _registry.Register(outer);

        Assert.Equal(new[] { beside, outer }.Order(), _registry.All().Select(root => root.Path).Order());
    }

    [Fact]
    public void Register_NoProjectFile_IsRefusedWithAMinimalConfigAndWritesNothing() {
        var folder = _tree.AddFolder("plain");

        var error = Assert.Throws<IndexUnavailableException>(() => _registry.Register(folder));

        Assert.Contains("[SearchableFiles.include]\n*\n", error.Message, StringComparison.Ordinal);
        var ignored = error.Message[error.Message.IndexOf("[SourceExplorer.ignore]", StringComparison.Ordinal)..].Split('\n');
        Assert.Contains(".env", ignored);
        Assert.Contains("appsettings.Local.json", ignored);
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder));
        Assert.Empty(_registry.All());
    }

    [Fact]
    public void All_FolderGone_IsKeptAsMissing() {
        var gone = _tree.AddProject("gone");
        var there = _tree.AddProject("there");
        _registry.Register(gone);
        _registry.Register(there);

        Directory.Delete(gone, recursive: true);

        Assert.Equal([new IndexRoot(gone, true), new IndexRoot(there, false)], _registry.All());
        Assert.Equal([there], _registry.Present());
        Assert.Null(_registry.Find(gone));
        Assert.Equal([gone, there], JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_file)));
    }

    [Fact]
    public void All_ProjectFileGone_IsMissing() {
        var root = _tree.AddProject("root");
        _registry.Register(root);

        File.Delete(Path.Combine(root, TestTree.ProjectFile));

        Assert.Equal([new IndexRoot(root, true)], _registry.All());
    }

    [Theory]
    [InlineData("[\"X:\\\\repos\"")]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("[\"repos\"]")]
    public void CorruptFile_IsAnErrorNamingItAndIsLeftUntouched(string content) {
        File.WriteAllText(_file, content);
        var root = _tree.AddProject("root");

        Action[] calls = [() => _registry.All(), () => _registry.Register(root), () => _registry.Unregister(root)];
        Assert.All(calls, call => Assert.Contains(_file, Assert.Throws<IndexUnavailableException>(call).Message, StringComparison.Ordinal));

        Assert.Equal(content, File.ReadAllText(_file));
    }

    [Fact]
    public void Unregister_Root_IsDroppedAndOthersStay() {
        var first = _tree.AddProject("first");
        var second = _tree.AddProject("second");
        _registry.Register(first);
        _registry.Register(second);

        Assert.Equal(first, _registry.Unregister(first.ToUpperInvariant() + @"\"));

        Assert.Equal([second], _registry.Present());
        var error = Assert.Throws<IndexUnavailableException>(() => _registry.Unregister(Path.Combine(second, "src")));
        Assert.Contains(second, error.Message, StringComparison.Ordinal);
    }
}
