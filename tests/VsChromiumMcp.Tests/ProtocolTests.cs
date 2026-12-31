using System.Text.Json;
using VsChromium.Protocol.Generated;

namespace VsChromiumMcp.Tests;

public class ProtocolTests {
    [Fact]
    public void Protocol_IndexLoaded_ParsesFromCache() {
        const string json = """{"operationId":3,"treeVersion":1,"fromCache":true}""";

        var loaded = JsonSerializer.Deserialize(json, ProtocolJsonContext.Default.FilesLoadedParams);

        Assert.NotNull(loaded);
        Assert.Equal(3, loaded.OperationId);
        Assert.Equal(1, loaded.TreeVersion);
        Assert.True(loaded.FromCache);
        Assert.Null(loaded.Error);
    }
}
