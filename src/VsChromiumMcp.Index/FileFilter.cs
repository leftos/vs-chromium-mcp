namespace VsChromiumMcp.Index;

/// <summary>File name globs to search in and to leave out.</summary>
internal sealed record FileFilter(IReadOnlyList<string> Includes, IReadOnlyList<string> Excludes) {
    private static readonly char[] Refused = ['/', '\\', '{', '}', '?', '"'];

    /// <summary>The filter that lets every file through.</summary>
    public static FileFilter Everything { get; } = new([], []);

    public bool IsEmpty => Includes.Count == 0 && Excludes.Count == 0;

    /// <summary>The filter for a searched file name; one without "*" is found anywhere in a file name.</summary>
    public static FileFilter ForName(string name) {
        return new FileFilter([name.Contains('*') ? name : $"*{name}*"], []);
    }

    /// <summary>Reads globs separated by ";", each excluding when it starts with "-".</summary>
    /// <exception cref="IndexUnavailableException">The text holds something other than file name globs.</exception>
    public static FileFilter Parse(string? text) {
        List<string> includes = [];
        List<string> excludes = [];
        foreach (var part in (text ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) {
            var isExclude = part[0] == '-';
            var glob = isExclude ? part[1..].Trim() : part;
            if (glob.Length == 0 || glob.IndexOfAny(Refused) >= 0) {
                throw new IndexUnavailableException(
                    $"file_filter takes file names such as *.cs or -*Tests.cs, not paths; narrow the folder instead: {text}"
                );
            }
            (isExclude ? excludes : includes).Add(glob);
        }
        return new FileFilter(includes, excludes);
    }
}
