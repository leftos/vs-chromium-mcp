namespace VsChromiumMcp.Shared;

/// <summary>A search for text in files.</summary>
/// <param name="Pattern">The text, or a regular expression.</param>
/// <param name="Folder">The absolute path of the folder or file to search.</param>
/// <param name="FileFilter">File name globs separated by ";", with "-" in front to exclude, or null for every file.</param>
/// <param name="MatchCase">True to tell upper case from lower case.</param>
/// <param name="WholeWord">True to find whole words only; refused with a regular expression.</param>
/// <param name="Regex">True when the pattern is a regular expression.</param>
/// <param name="MaxResults">The most matches to answer with.</param>
public sealed record TextSearchRequest(
    string Pattern,
    string Folder,
    string? FileFilter,
    bool MatchCase,
    bool WholeWord,
    bool Regex,
    int MaxResults
);

/// <summary>A search for file names.</summary>
/// <param name="Pattern">A part of a file name, a glob with "*", or a regular expression.</param>
/// <param name="Folder">The absolute path of the folder to search.</param>
/// <param name="MatchCase">True to tell upper case from lower case.</param>
/// <param name="Regex">True when the pattern is a regular expression, matched against the path below the folder.</param>
/// <param name="MaxResults">The most files to answer with.</param>
public sealed record FileSearchRequest(string Pattern, string Folder, bool MatchCase, bool Regex, int MaxResults);
