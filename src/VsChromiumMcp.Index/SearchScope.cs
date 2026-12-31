namespace VsChromiumMcp.Index;

/// <summary>The folder or file a search covers.</summary>
/// <param name="Root">The indexed root it is in.</param>
/// <param name="RelativePath">Its path below the root, or an empty text for the root itself.</param>
/// <param name="IsFile">True for a file.</param>
internal sealed record SearchScope(string Root, string RelativePath, bool IsFile) {
    public bool IsRoot => RelativePath.Length == 0;

    public string FullPath => Path.Combine(Root, RelativePath);

    /// <summary>The file that says what is indexed.</summary>
    public string ConfigFile => RootRegistry.ProjectFile(Root);

    /// <summary>Finds the root of a folder or file named by a caller.</summary>
    /// <param name="folder">The absolute path the caller gave.</param>
    /// <param name="roots">The indexed roots, none inside another.</param>
    /// <exception cref="IndexUnavailableException">It cannot be searched; the message says why.</exception>
    public static SearchScope Resolve(string folder, IReadOnlyList<string> roots) {
        var path = AbsolutePath(folder);
        var root = roots.FirstOrDefault(root => PathOf.IsInside(root, path)) ?? throw new IndexUnavailableException($"{path} is not indexed; use rg");
        var relativePath = PathOf.Below(root, path);
        if (relativePath.IndexOfAny([';', '"']) >= 0 || relativePath.Split('\\').Any(name => name.StartsWith('-'))) {
            throw new IndexUnavailableException($"{path} has a character the index cannot search by (; or \" or a leading -); use rg");
        }
        if (IsBehindLink(root, path)) {
            throw new IndexUnavailableException($"{path} is a linked folder, which the index does not follow; use rg");
        }
        return new SearchScope(root, PathOf.InDiskCase(root, relativePath), File.Exists(path));
    }

    /// <summary>Checks that a path given by a caller is absolute and exists, and returns it in its normal form.</summary>
    /// <exception cref="IndexUnavailableException">It is not; the message says why.</exception>
    public static string AbsolutePath(string folder) {
        if (!Path.IsPathFullyQualified(folder)) {
            throw new IndexUnavailableException($@"folder must be an absolute Windows path, such as X:\dev\repo: {folder}");
        }
        var path = PathOf.Normal(folder);
        return Path.Exists(path) ? path : throw new IndexUnavailableException($"no such folder: {folder}");
    }

    // A file that is a link itself is indexed; only the folders above it count.
    private static bool IsBehindLink(string root, string path) {
        for (var folder = path; !PathOf.AreSame(folder, root); folder = Path.GetDirectoryName(folder)!) {
            if (Directory.Exists(folder) && new DirectoryInfo(folder).LinkTarget is not null) {
                return true;
            }
        }
        return false;
    }

    /// <summary>Says whether a path below the root is this folder or file, or is inside it.</summary>
    public bool Covers(string relativePath) {
        return IsRoot || PathOf.IsInside(RelativePath, relativePath);
    }
}
