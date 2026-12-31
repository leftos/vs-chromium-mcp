using System.IO.Enumeration;

namespace VsChromiumMcp.Index;

/// <summary>
/// Decides by its name alone whether a file counts in a search. The pattern sent to the indexer may let more files
/// through, never fewer.
/// </summary>
/// <param name="filter">The names to search in and to leave out, in any letter case.</param>
internal sealed class NameFilter(FileFilter filter) {
    /// <summary>Says whether the last part of a path is a name to search in, and not that of a secrets file.</summary>
    public bool Allows(string path) {
        var name = Path.GetFileName(path);
        return !SecretNames.IsSecret(name)
            && !filter.Excludes.Any(glob => Matches(glob, name))
            && (filter.Includes.Count == 0 || filter.Includes.Any(glob => Matches(glob, name)));
    }

    private static bool Matches(string glob, string name) {
        return FileSystemName.MatchesSimpleExpression(glob, name, ignoreCase: true);
    }
}
