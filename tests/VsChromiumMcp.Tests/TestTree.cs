using System.Text;

namespace VsChromiumMcp.Tests;

/// <summary>A temporary folder for a test's files, deleted at the end.</summary>
internal sealed class TestTree : IDisposable {
    public const string ProjectFile = "vs-chromium-project.txt";

    public string Folder { get; } = Directory.CreateTempSubdirectory("vs-chromium-mcp-test-").FullName;

    /// <summary>The path of the published server.</summary>
    public static string ServerPath { get; } =
        Path.Combine(RepositoryRoot(), @"vendor-build\publish\win-x64\VsChromium.Server.exe");

    public string PathOf(string relativePath) {
        return Path.GetFullPath(Path.Combine(Folder, relativePath));
    }

    public string AddFolder(string relativePath) {
        return Directory.CreateDirectory(PathOf(relativePath)).FullName;
    }

    public string AddFile(string relativePath, string text) {
        return AddFile(relativePath, text, new UTF8Encoding(false));
    }

    public string AddFile(string relativePath, string text, Encoding encoding) {
        var path = PathOf(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, encoding);
        return path;
    }

    /// <summary>Adds a folder with a project file that indexes everything in it, and returns its path.</summary>
    public string AddProject(string relativePath) {
        return Path.GetDirectoryName(AddFile(Path.Combine(relativePath, ProjectFile), "[SearchableFiles.include]\n*\n"))!;
    }

    public void Dispose() {
        Directory.Delete(Folder, recursive: true);
    }

    public static string RepositoryRoot() {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "VsChromiumMcp.slnx"))) {
            folder = folder.Parent;
        }
        Assert.NotNull(folder);
        return folder.FullName;
    }
}
