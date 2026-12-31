using System.ComponentModel;
using ModelContextProtocol.Server;
using VsChromiumMcp.Shared;

namespace VsChromiumMcp;

/// <summary>The MCP tools. The daemon writes the whole text of each answer.</summary>
[McpServerToolType]
public static class VsChromiumTools {
    private const int DefaultMaxResults = 200;
    private const int MaxMaxResults = 5000;

    private const string NotIndexed =
        "Some file kinds and build folders are not indexed, and a file written in the last 30 s may be missing; use rg for those. ";

    private const string FolderDescription =
        "Absolute Windows path of the folder to search, such as X:\\dev\\repo. Use the repo or worktree you work in.";

    [McpServerTool(Name = "vs_chromium_search_text", ReadOnly = true)]
    [Description(
        "Searches the text of all indexed files under a folder, in milliseconds. "
            + "Prefer it over grep or rg in an indexed folder. "
            + NotIndexed
            + "Answers with each file's path, then line:column: text. "
            + "In a file with a line over 100 KB, such as minified code, a match can be missed."
    )]
    public static Task<string> SearchTextAsync(
        [Description(
            "The text to find, on one line and at least 2 characters, taken literally unless regex is true."
        )] string pattern,
        [Description(FolderDescription + " A file is allowed too.")] string folder,
        [Description(
            "File names to search, separated by \";\", with - in front to leave out: *.cs;-*Tests.cs. "
                + "A name without * is a whole file name. Takes no paths; narrow the folder instead."
        )] string? file_filter = null,
        [Description("Tell upper case from lower case.")] bool match_case = false,
        [Description("Find whole words only. Plain text only.")] bool whole_word = false,
        [Description(
            "Read pattern as a regular expression: .NET syntax without backtracking, so no lookaround and no backreferences. "
                + "It matches within one line, and $ does not match before CRLF."
        )] bool regex = false,
        [Description("The most matching lines to return, 1 to 5000.")] int max_results = DefaultMaxResults,
        CancellationToken cancellationToken = default
    ) {
        var request = new TextSearchRequest(pattern, folder, file_filter, match_case, whole_word, regex, HoldToRange(max_results));
        return DaemonClient.CallAsync(PipeMethods.SearchText, request, cancellationToken);
    }

    [McpServerTool(Name = "vs_chromium_search_files", ReadOnly = true)]
    [Description(
        "Finds indexed files under a folder by name, in milliseconds. " + NotIndexed + "Answers with one absolute path per line."
    )]
    public static Task<string> SearchFilesAsync(
        [Description(
            "A part of a file name, or a whole name with * wildcards such as *Tests.cs. Takes no paths unless regex is true."
        )] string pattern,
        [Description(FolderDescription)] string folder,
        [Description("Tell upper case from lower case.")] bool match_case = false,
        [Description(
            "Read pattern as a regular expression: .NET syntax without backtracking. "
                + "It is matched against the path below the folder, "
                + @"with \ between folders, so write \\ for each."
        )] bool regex = false,
        [Description("The most files to return, 1 to 5000.")] int max_results = DefaultMaxResults,
        CancellationToken cancellationToken = default
    ) {
        var request = new FileSearchRequest(pattern, folder, match_case, regex, HoldToRange(max_results));
        return DaemonClient.CallAsync(PipeMethods.SearchFiles, request, cancellationToken);
    }

    [McpServerTool(Name = "vs_chromium_ensure_indexed")]
    [Description(
        "Makes sure a folder is indexed, and waits up to 30 s until it can be searched; the answer says whether it can. "
            + "The folder, or one above it, must hold a vs-chromium-project.txt, which says what is indexed. "
            + "Not needed again for a folder inside an indexed one."
    )]
    public static Task<string> EnsureIndexedAsync(
        [Description("Absolute Windows path of the folder.")] string path,
        CancellationToken cancellationToken = default
    ) {
        return DaemonClient.CallAsync(PipeMethods.EnsureIndexed, new PathRequest(path), cancellationToken);
    }

    [McpServerTool(Name = "vs_chromium_remove_indexed")]
    [Description("Stops indexing a root folder. Deletes no files. vs_chromium_status lists the roots.")]
    public static Task<string> RemoveIndexedAsync(
        [Description("Absolute Windows path of the root, as vs_chromium_status shows it.")] string path,
        CancellationToken cancellationToken = default
    ) {
        return DaemonClient.CallAsync(PipeMethods.RemoveIndexed, new PathRequest(path), cancellationToken);
    }

    [McpServerTool(Name = "vs_chromium_status", ReadOnly = true)]
    [Description("Shows whether the index is ready, when it was last updated, the indexed root folders and the log file.")]
    public static Task<string> StatusAsync(CancellationToken cancellationToken = default) {
        return DaemonClient.CallAsync(PipeMethods.Status, null, cancellationToken);
    }

    private static int HoldToRange(int maxResults) {
        return Math.Clamp(maxResults, 1, MaxMaxResults);
    }
}
