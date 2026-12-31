using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VsChromiumMcp.Shared;

/// <summary>The one line a client sends over a pipe connection.</summary>
/// <param name="Method">One of <see cref="PipeMethods"/>.</param>
/// <param name="Arguments">The arguments of the method, or null when it has none.</param>
public sealed record PipeRequest(string Method, JsonElement? Arguments);

/// <summary>The one line the daemon answers with before it closes the connection. One of the two is set.</summary>
/// <param name="Text">The answer, as the user reads it.</param>
/// <param name="Error">Why there is none, as the user reads it.</param>
public sealed record PipeResponse(string? Text, string? Error);

/// <summary>The arguments of a method that is about one folder.</summary>
/// <param name="Path">The absolute path of the folder.</param>
public sealed record PathRequest(string Path);

public static class PipeMethods {
    public const string SearchText = "search_text";
    public const string SearchFiles = "search_files";
    public const string EnsureIndexed = "ensure_indexed";
    public const string RemoveIndexed = "remove_indexed";
    public const string Status = "status";
}

public static class PipeJson {
    /// <summary>The format of both lines. Values that are null are left out.</summary>
    public static JsonSerializerOptions Options { get; } =
        new(JsonSerializerDefaults.Web) {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
}
