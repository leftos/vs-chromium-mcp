using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VsChromiumMcp.Tests;

/// <summary>A VsChromiumMcp.exe spoken to over its standard input and output, one request at a time.</summary>
internal sealed class McpProcess {
    private const string ProtocolVersion = "2025-06-18";

    private int _lastId;

    private McpProcess(Process process) {
        Process = process;
    }

    public Process Process { get; }

    /// <param name="home">The folder the daemon keeps its files in.</param>
    /// <param name="started">Receives the process, which the caller ends.</param>
    public static async Task<McpProcess> StartAsync(string home, List<Process> started) {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var path = Path.Combine(TestTree.RepositoryRoot(), @"src\VsChromiumMcp\bin", configuration, @"net10.0-windows\VsChromiumMcp.exe");
        var startInfo = new ProcessStartInfo(path) {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
        };
        startInfo.Environment["VSCHROMIUM_MCP_HOME"] = home;
        var process = Process.Start(startInfo);
        Assert.NotNull(process);
        started.Add(process);
        process.BeginErrorReadLine();
        var client = new McpProcess(process);
        var parameters = new JsonObject {
            ["protocolVersion"] = ProtocolVersion,
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "test", ["version"] = "1" },
        };
        await client.RequestAsync("initialize", parameters);
        await client.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" });
        return client;
    }

    /// <summary>Calls a tool, and returns the text of its answer or of its error.</summary>
    public async Task<(bool IsError, string Text)> CallToolAsync(string name, JsonObject arguments) {
        var result = await RequestAsync("tools/call", new JsonObject { ["name"] = name, ["arguments"] = arguments });
        var isError = result.TryGetProperty("isError", out var value) && value.GetBoolean();
        return (isError, result.GetProperty("content")[0].GetProperty("text").GetString() ?? "");
    }

    public async Task<JsonElement> RequestAsync(string method, JsonObject parameters) {
        var id = ++_lastId;
        await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
        while (true) {
            var line = await Hang.Guarded(Process.StandardOutput.ReadLineAsync(), $"the answer to {method}");
            Assert.NotNull(line);
            var message = JsonElement.Parse(line);
            if (message.TryGetProperty("id", out var answered) && answered.GetInt32() == id) {
                Assert.True(message.TryGetProperty("result", out var result), line);
                return result;
            }
        }
    }

    private async Task SendAsync(JsonObject message) {
        await Process.StandardInput.WriteLineAsync(message.ToJsonString());
        await Process.StandardInput.FlushAsync();
    }
}
