namespace VsChromiumMcp.Index;

/// <summary>
/// Builds the path patterns of the indexer that limit a search to a folder and to file names. A pattern may let too many
/// files through, never too few: <see cref="NameFilter"/> decides which ones count.
/// </summary>
internal static class FolderPattern {
    /// <summary>The pattern of the files a text search covers.</summary>
    public static string ForText(SearchScope scope, FileFilter filter) {
        if (scope.IsFile) {
            return $"/{Relative(scope)}";
        }
        IEnumerable<string> includes =
            filter.Includes.Count > 0 ? filter.Includes.SelectMany(glob => AtAnyDepth(scope, glob))
            : scope.IsRoot ? []
            : [$"/{Relative(scope)}/"];
        return Join(scope, includes, filter.Excludes);
    }

    /// <summary>The pattern of a search for file names; a name without "*" is found anywhere in a file name.</summary>
    public static string ForFiles(SearchScope scope, string name) {
        return Join(scope, FileFilter.ForName(name).Includes.SelectMany(glob => AtAnyDepth(scope, glob)), []);
    }

    /// <summary>The pattern of all files, also of those with secrets names.</summary>
    public static string ForEveryFile(SearchScope scope) {
        return string.Join(';', AtAnyDepth(scope, "*"));
    }

    // "**/x" misses a file x in a folder whose name starts with x, so the root needs one pattern for its own files
    // and one for those below.
    private static IEnumerable<string> AtAnyDepth(SearchScope scope, string name) {
        return scope.IsRoot ? [$"/{name}", $"/*/**/{name}"] : [$"/{Relative(scope)}/**/{name}"];
    }

    private static string Relative(SearchScope scope) {
        return scope.RelativePath.Replace('\\', '/');
    }

    // A bare name in an exclude would match folders too, and hide everything below them. So would "/x" for a folder x at
    // the top of the root, so the files x there are not excluded here.
    private static string Join(SearchScope scope, IEnumerable<string> includes, IEnumerable<string> excludes) {
        var folders = scope.IsRoot ? "/*" : $"/{Relative(scope)}";
        var excluded = excludes.Concat(SecretNames.Patterns).Select(name => $"-{folders}/**/{name}");
        return string.Join(';', [.. includes, .. excluded]);
    }
}
