using System.Collections.Concurrent;

namespace VsChromiumMcp.Index;

/// <summary>Finds the file behind a path that is a link or goes through linked folders.</summary>
internal sealed class LinkTargets {
    private readonly ConcurrentDictionary<string, string> _folders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The path of the file itself, which is the given one when there is no link.</summary>
    /// <exception cref="IOException">A link cannot be followed.</exception>
    public string Find(string file) {
        var path = Path.Combine(FindFolder(Path.GetDirectoryName(file)!), Path.GetFileName(file));
        return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
    }

    private string FindFolder(string folder) {
        return _folders.GetOrAdd(
            folder,
            _ => {
                if (Path.GetDirectoryName(folder) is not { } parent) {
                    return folder;
                }
                var path = Path.Combine(FindFolder(parent), Path.GetFileName(folder));
                return Directory.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
            }
        );
    }
}
