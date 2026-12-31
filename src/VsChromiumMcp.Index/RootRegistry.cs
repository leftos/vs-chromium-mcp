using System.Text.Json;

namespace VsChromiumMcp.Index;

/// <summary>A registered folder.</summary>
/// <param name="Path">Its absolute path.</param>
/// <param name="IsMissing">True when the folder or its project file does not exist now, so it cannot be indexed.</param>
public sealed record IndexRoot(string Path, bool IsMissing);

/// <summary>
/// The folders to index, kept in a file that is read for each question, so an entry repaired by hand counts at once.
/// </summary>
public sealed class RootRegistry {
    private const string ProjectFileName = "vs-chromium-project.txt";

    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true };

    private readonly Lock _lock = new();
    private readonly string _file;

    /// <param name="folder">The existing folder that holds projects.json.</param>
    public RootRegistry(string folder) {
        _file = Path.Combine(folder, "projects.json");
    }

    /// <summary>Every registered folder.</summary>
    /// <exception cref="IndexUnavailableException">The file cannot be read.</exception>
    public IReadOnlyList<IndexRoot> All() {
        lock (_lock) {
            return [.. Load().Select(root => new IndexRoot(root, !HasProjectFile(root)))];
        }
    }

    /// <summary>The folders to give to the indexer: those not missing and not inside another one.</summary>
    /// <exception cref="IndexUnavailableException">The file cannot be read.</exception>
    public IReadOnlyList<string> Present() {
        var present = All().Where(root => !root.IsMissing).Select(root => root.Path).ToList();
        return [.. present.Where(root => !present.Exists(other => !PathOf.AreSame(other, root) && PathOf.IsInside(other, root)))];
    }

    /// <summary>The root that covers a path, or null.</summary>
    /// <exception cref="IndexUnavailableException">The file cannot be read.</exception>
    public string? Find(string path) {
        return Present().FirstOrDefault(root => PathOf.IsInside(root, PathOf.Normal(path)));
    }

    /// <summary>
    /// Registers the outermost folder that holds a project file and covers the path, and drops the entries inside
    /// it. A path under a registered root changes nothing. Returns the root.
    /// </summary>
    /// <exception cref="IndexUnavailableException">No such folder has a project file, or the file cannot be read.</exception>
    public string Register(string path) {
        lock (_lock) {
            if (Find(path) is { } covering) {
                return covering;
            }
            var root = FindOutermost(PathOf.Normal(path)) ?? throw NoProjectFile(path);
            Save([.. Load().Where(entry => !PathOf.IsInside(root, entry)), root]);
            return root;
        }
    }

    /// <summary>Drops a root and returns it as it was registered.</summary>
    /// <exception cref="IndexUnavailableException">The path is not a registered root, or the file cannot be read.</exception>
    public string Unregister(string path) {
        if (!Path.IsPathFullyQualified(path)) {
            throw new IndexUnavailableException($"path must be an absolute Windows path: {path}");
        }
        lock (_lock) {
            var roots = Load();
            var root = roots.Find(entry => PathOf.AreSame(entry, PathOf.Normal(path)));
            if (root is null) {
                var known = roots.Count == 0 ? "none" : string.Join(", ", roots);
                throw new IndexUnavailableException($"{path} is not a registered root; the registered roots are: {known}");
            }
            Save([.. roots.Where(entry => entry != root)]);
            return root;
        }
    }

    internal static string ProjectFile(string root) {
        return Path.Combine(root, ProjectFileName);
    }

    private static bool HasProjectFile(string folder) {
        return File.Exists(ProjectFile(folder));
    }

    private static string? FindOutermost(string path) {
        string? outermost = null;
        for (var folder = path; folder is not null; folder = Path.GetDirectoryName(folder)) {
            outermost = HasProjectFile(folder) ? folder : outermost;
        }
        return outermost;
    }

    private static IndexUnavailableException NoProjectFile(string path) {
        var secrets = string.Join('\n', SecretNames.Patterns);
        return new IndexUnavailableException(
            $"{path} cannot be indexed: neither it nor a folder above it holds a {ProjectFileName}. "
                + "Create one in the folder to index; it covers everything below that folder. A minimal one:\n\n"
                + $"[SourceExplorer.ignore]\n.git/\nnode_modules/\nbin/\nobj/\n{secrets}\n\n[SearchableFiles.include]\n*\n"
        );
    }

    private List<string> Load() {
        if (!File.Exists(_file)) {
            return [];
        }
        try {
            var roots = JsonSerializer.Deserialize<string?[]>(File.ReadAllText(_file)) ?? throw new JsonException("the list is null");
            return [.. roots.Select(ToRoot).Distinct(StringComparer.OrdinalIgnoreCase)];
        } catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) {
            throw new IndexUnavailableException($"{_file} cannot be read as a list of folders; repair or delete it: {ex.Message}", ex);
        }
    }

    private static string ToRoot(string? entry) {
        return entry is not null && Path.IsPathFullyQualified(entry)
            ? PathOf.Normal(entry)
            : throw new JsonException($"\"{entry}\" is not an absolute path");
    }

    // The rename replaces the file in one step, so a crash leaves either the old list or the new one.
    private void Save(string[] roots) {
        var temporary = _file + ".new";
        File.WriteAllText(temporary, JsonSerializer.Serialize(roots, Format));
        File.Move(temporary, _file, overwrite: true);
    }
}
