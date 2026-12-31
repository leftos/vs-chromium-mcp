using Microsoft.Extensions.Time.Testing;
using VsChromium.Protocol.Generated;
using VsChromiumMcp.Index;

namespace VsChromiumMcp.Tests;

public sealed class RealServerTests : IDisposable {
    private readonly string _folder = Directory.CreateTempSubdirectory("vs-chromium-mcp-test-").FullName;

    public void Dispose() {
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    [Trait("Category", "RealServer")]
    public async Task IndexHost_RealServer_AnswersASearchAndStops() {
        var serverPath = TestTree.ServerPath;
        Assert.True(File.Exists(serverPath), "run scripts/build-vendor.ps1 first");
        var project = Directory.CreateDirectory(Path.Combine(_folder, "project")).FullName;
        var cancellationToken = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(Path.Combine(project, "vs-chromium-project.txt"), "[SearchableFiles.include]\n*.cs\n", cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(project, "Sample.cs"), "class Sample { int needleInHaystack; }\n", cancellationToken);
        ServerProcess? server = null;
        // The clock stands still, so a slow machine cannot run into the deadline of the host.
        var host = new IndexHost(
            () => server = ServerProcess.Start(serverPath, Path.Combine(_folder, "cache"), _ => { }),
            [project],
            new FakeTimeProvider(),
            _ => { },
            "daemon.log"
        );

        var search = new SearchParams { Query = new SearchQuery { Text = "needleInHaystack" }, MaxResults = 10 };
        UnitResult<SearchCodeResult> answer;
        try {
            answer = await Hang.Guarded(host.RunUnitAsync(client => client.SearchCodeAsync(search), cancellationToken), "the search");
        } finally {
            await Hang.Guarded(host.StopAsync(), "the server to exit");
        }

        Assert.Equal(1, answer.Value.HitCount);
        Assert.NotNull(server);
        Assert.True(server.Exited.IsCompletedSuccessfully);
        Assert.Equal(0, await server.Exited);
        Assert.Equal(IndexProcessState.Stopped, host.Status.State);
    }
}
