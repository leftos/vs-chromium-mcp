namespace VsChromiumMcp.Index;

/// <summary>Compares Windows paths, in any letter case.</summary>
internal static class PathOf {
    /// <summary>The absolute path without a separator at its end, except for the root of a drive.</summary>
    public static string Normal(string path) {
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    public static bool AreSame(string left, string right) {
        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Says whether a path is the folder itself or anything below it.</summary>
    public static bool IsInside(string folder, string path) {
        var prefix = Path.EndsInDirectorySeparator(folder) ? folder : folder + '\\';
        return AreSame(folder, path) || path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The path relative to a folder it is inside, or an empty text for the folder itself.</summary>
    public static string Below(string folder, string path) {
        return AreSame(folder, path) ? "" : path[folder.Length..].TrimStart('\\');
    }

    /// <summary>A path below a folder, in the letter case it has on disk, which a search that matches the case needs.</summary>
    public static string InDiskCase(string folder, string relativePath) {
        var result = "";
        foreach (var name in relativePath.Split('\\', StringSplitOptions.RemoveEmptyEntries)) {
            var parent = new DirectoryInfo(Path.Combine(folder, result));
            var entry = parent.EnumerateFileSystemInfos(name).FirstOrDefault();
            result = Path.Combine(result, entry?.Name ?? name);
        }
        return result;
    }
}
