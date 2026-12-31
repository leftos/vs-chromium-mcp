using System.Text;
using Microsoft.Extensions.Time.Testing;
using VsChromiumMcp.Index;

namespace VsChromiumMcp.Tests;

/// <summary>The real server over roots of a temporary tree. The clock stands still, so a slow machine meets no deadline.</summary>
internal sealed class RealIndex : IAsyncDisposable {
    private readonly IndexHost _host;
    private readonly IndexedRoots _roots;

    public RealIndex(TestTree tree, params string[] roots) {
        Assert.True(File.Exists(TestTree.ServerPath), "run scripts/build-vendor.ps1 first");
        var home = tree.AddFolder("home");
        var cache = tree.PathOf(@"home\cache");
        var registry = new RootRegistry(home);
        foreach (var root in roots) {
            registry.Register(root);
        }
        _host = new IndexHost(() => ServerProcess.Start(TestTree.ServerPath, cache, _ => { }), [], new FakeTimeProvider(), _ => { }, "daemon.log");
        _roots = new IndexedRoots(registry, _host, "daemon.log");
        Service = new SearchService(_host, _roots);
    }

    public SearchService Service { get; }

    /// <summary>Sends requests to the server without the search service.</summary>
    public async Task<T> RunUnitAsync<T>(Func<IndexUnitClient, Task<T>> unit) {
        await _roots.ApplyAsync(CancellationToken.None);
        return (await Hang.Guarded(_host.RunUnitAsync(unit, CancellationToken.None), "the unit")).Value;
    }

    public async ValueTask DisposeAsync() {
        await Hang.Guarded(_host.StopAsync(), "the server to exit");
    }
}

/// <summary>One tree, indexed once for all tests of a class.</summary>
public sealed class IndexedTreeFixture : IAsyncLifetime {
    private const string Config = "[SourceExplorer.ignore]\nbuild/\n[SearchableFiles.include]\n*\n[SearchableFiles.ignore]\n*.lock\n";

    private static readonly string[] NeedleFiles =
    [
        "top.cs", "a/x.cs", "a/x.md", "a/b/y.cs", "a/b/c/z.cs", "a/tests/t.cs", "ab/n.cs", "a/.env", "a/b/.env.local",
        "a/b/environment.cs", "a/b/my.env.cs", "a/k.pem", "a/k.pem.txt", "a/id_rsa", "a/id_rsa_old", "a/mid_rsa.cs", "a/dep.lock",
        "a/we ird#1/[q].cs", "a/appsettings.Local.json", "a/Foo.cs", "a/FooBar.cs", "a/b/Foo.cs", "a+b/p.cs",
        "build/out.cs", "locks/one.lock",
    ];

    // In folders whose names look like the name of a file to find or to leave out.
    private static readonly string[] AcornFiles =
    [
        "LICENSES/LICENSE", "names/LICENSES/LICENSE", "names/sub/LICENSES/LICENSE", "names/tests/kept.txt", "names/.env/inside.txt",
    ];

    private readonly TestTree _tree = new();
    private RealIndex? _index;

    public string Root { get; private set; } = "";

    public SearchService Service => _index!.Service;

    public ValueTask InitializeAsync() {
        Root = Path.GetDirectoryName(_tree.AddFile($@"root\{TestTree.ProjectFile}", Config))!;
        foreach (var file in NeedleFiles) {
            _tree.AddFile($"root/{file}", "needle\n");
        }
        foreach (var file in AcornFiles) {
            _tree.AddFile($"root/{file}", "acorn\n");
        }
        _tree.AddFile("root/a/u16.cs", "needle\n", new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
        _tree.AddFile("root/a/u16n.cs", "needle\n", new UnicodeEncoding(bigEndian: false, byteOrderMark: false));
        _tree.AddFile("root/text/stars.cs", "first\r\n  int* p;\r\nintx q;\r\na**b\r\n");
        _tree.AddFile("root/text/twice.cs", "\n  twice and twice\n");
        _index = new RealIndex(_tree, Root);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() {
        if (_index is not null) {
            await _index.DisposeAsync();
        }
        _tree.Dispose();
    }
}
