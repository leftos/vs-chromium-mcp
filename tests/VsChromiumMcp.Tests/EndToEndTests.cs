using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VsChromiumMcp.Tests;

/// <summary>The built programs together, with a home folder of their own, so they never meet an installed daemon.</summary>
[Trait("Category", "RealServer")]
public sealed partial class EndToEndTests : IAsyncDisposable {
    private const string SearchText = "vs_chromium_search_text";

    private readonly TestTree _tree = new();
    private readonly List<Process> _processes = [];
    private readonly HashSet<int> _indexerIds = [];
    private readonly string _home;

    public EndToEndTests() {
        _home = _tree.AddFolder("home");
    }

    // The clients end first, so that none starts a daemon anew, and the daemon before its indexer for the same reason.
    public async ValueTask DisposeAsync() {
        FindDaemon();
        foreach (var process in _processes) {
            process.Kill();
        }
        await AssertGoneAsync();
        FindIndexers();
        foreach (var process in _processes) {
            process.Kill();
        }
        await AssertGoneAsync();
        _processes.ForEach(process => process.Dispose());
        _tree.Dispose();
    }

    [Fact]
    public async Task Tools_OverStdio_IndexSearchAndSurviveTheEndOfTheIndexer() {
        var root = _tree.AddProject("root");
        var apples = _tree.AddFile(@"root\apples.txt", "one\n  appleword here\n");
        var pears = _tree.AddFile(@"root\pears.txt", "pearword there\n");
        var client = await StartClientAsync();

        var tools = await client.RequestAsync("tools/list", []);
        Assert.Equal(
            [
                "vs_chromium_ensure_indexed",
                "vs_chromium_remove_indexed",
                "vs_chromium_search_files",
                SearchText,
                "vs_chromium_status",
            ],
            tools.GetProperty("tools").EnumerateArray().Select(tool => tool.GetProperty("name").GetString()).Order(StringComparer.Ordinal)
        );

        var refused = await client.CallToolAsync(SearchText, Search("appleword", root));
        Assert.True(refused.IsError);
        Assert.EndsWith($"{root} is not indexed; use rg", refused.Text, StringComparison.Ordinal);

        await EnsureIndexedAsync(client, root);
        Assert.Contains($"{apples}\n2:3: appleword here\n", await FindAsync(client, "appleword", root), StringComparison.Ordinal);

        var other = await StartClientAsync();
        await Task.WhenAll(
            SearchRepeatedlyAsync(client, root, "appleword", apples, "pear"),
            SearchRepeatedlyAsync(other, root, "pearword", pears, "apple")
        );

        FindIndexers();
        var indexer = _processes.FindLast(process => _indexerIds.Contains(process.Id));
        Assert.NotNull(indexer);
        indexer.Kill();
        Assert.Contains($"{pears}\n1:1: pearword there\n", await FindAsync(other, "pearword", root), StringComparison.Ordinal);
    }

    private static async Task SearchRepeatedlyAsync(McpProcess client, string root, string word, string file, string otherWord) {
        for (var search = 1; search <= 10; search++) {
            var answer = await FindAsync(client, word, root);
            Assert.Contains(file, answer, StringComparison.Ordinal);
            Assert.DoesNotContain(otherWord, answer, StringComparison.Ordinal);
        }
    }

    private Task<McpProcess> StartClientAsync() {
        return McpProcess.StartAsync(_home, _processes);
    }

    private static JsonObject Search(string pattern, string folder) {
        return new JsonObject { ["pattern"] = pattern, ["folder"] = folder };
    }

    // On a busy machine the index can need longer than one call waits; the call is then made again.
    private static Task EnsureIndexedAsync(McpProcess client, string root) {
        return Hang.Guarded(RepeatAsync(), "the index to be ready");

        async Task RepeatAsync() {
            while (true) {
                var (isError, text) = await client.CallToolAsync("vs_chromium_ensure_indexed", new JsonObject { ["path"] = root });
                Assert.False(isError, text);
                if (text == $"{root} is indexed and ready to search.") {
                    return;
                }
                Assert.Contains("is not ready yet", text, StringComparison.Ordinal);
            }
        }
    }

    private static Task<string> FindAsync(McpProcess client, string pattern, string root) {
        return Hang.Guarded(RepeatAsync(), $"an answer to the search for {pattern}");

        async Task<string> RepeatAsync() {
            while (true) {
                var (isError, text) = await client.CallToolAsync(SearchText, Search(pattern, root));
                if (!isError) {
                    return text;
                }
                Assert.Contains("The index is not ready", text, StringComparison.Ordinal);
            }
        }
    }

    private void FindDaemon() {
        var pidFile = Path.Combine(_home, "daemon.pid");
        if (File.Exists(pidFile)) {
            Hold(int.Parse(File.ReadAllText(pidFile), CultureInfo.InvariantCulture), "VsChromiumMcp.Daemon");
        }
    }

    // The daemon's log names every indexer it started.
    private void FindIndexers() {
        var logs = Path.Combine(_home, "logs");
        if (!Directory.Exists(logs)) {
            return;
        }
        foreach (var log in Directory.EnumerateFiles(logs)) {
            using var reader = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            foreach (Match match in StartedIndexer().Matches(reader.ReadToEnd())) {
                var id = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                if (_indexerIds.Add(id)) {
                    Hold(id, "VsChromium.Server");
                }
            }
        }
    }

    // A process that is gone already needs no ending; its number may even belong to another program.
    private void Hold(int id, string name) {
        var process = Array.Find(Process.GetProcessesByName(name), candidate => candidate.Id == id);
        if (process is not null) {
            _processes.Add(process);
        }
    }

    private async Task AssertGoneAsync() {
        foreach (var process in _processes) {
            await Hang.Guarded(process.WaitForExitAsync(CancellationToken.None), $"process {process.Id} to be gone");
            Assert.True(process.HasExited);
        }
    }

    [GeneratedRegex(@"started indexer process (\d+)")]
    private static partial Regex StartedIndexer();
}
