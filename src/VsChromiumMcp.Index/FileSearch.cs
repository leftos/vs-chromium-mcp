using System.Text.RegularExpressions;
using VsChromium.Protocol.Generated;
using VsChromiumMcp.Shared;

namespace VsChromiumMcp.Index;

/// <summary>What a file name search found.</summary>
/// <param name="Scope">What was searched.</param>
/// <param name="Files">The paths of the files below the root.</param>
/// <param name="HasSecrets">True when the search is one for secrets names too, or a file was left out for its name.</param>
internal sealed record FileHits(SearchScope Scope, IReadOnlyList<string> Files, bool HasSecrets);

/// <summary>The unit of a file name search.</summary>
/// <param name="request">The search.</param>
/// <param name="regex">The regular expression to match here against each path below the folder, or null for a file name.</param>
internal sealed class FileSearch(FileSearchRequest request, Regex? regex) {
    /// <exception cref="IndexUnavailableException">The folder cannot be searched; the message says why.</exception>
    public async Task<FileHits> RunAsync(IndexUnitClient client) {
        var scope = SearchScope.Resolve(request.Folder, client.Roots);
        var hits = regex is null ? await FindNamesAsync(client, scope) : await MatchPathsAsync(client, scope, regex);
        if (hits.Files.Count == 0 && await SearchService.FindDetailsAsync(client, scope) is not { FileCount: > 0 }) {
            throw new IndexUnavailableException(SearchService.NothingIndexed(scope));
        }
        return hits;
    }

    public string WriteAnswer(FileHits hits, SearchAnswer answer) {
        var isCut = hits.Files.Count > request.MaxResults;
        var shown = hits.Files.Take(request.MaxResults).ToList();
        var count = SearchAnswer.Count(shown.Count, "file", "files");
        answer.AddLine(
            isCut
                ? $"First {count} under {hits.Scope.FullPath}, more exist; narrow the folder or the pattern."
                : $"{count} found under {hits.Scope.FullPath}"
        );
        shown.ForEach(file => answer.AddLine(Path.Combine(hits.Scope.Root, file)));
        answer.HasSecrets = hits.HasSecrets;
        return answer.Finish();
    }

    private async Task<FileHits> FindNamesAsync(IndexUnitClient client, SearchScope scope) {
        var filter = new NameFilter(FileFilter.ForName(request.Pattern));
        var query = new SearchQuery { Text = FolderPattern.ForFiles(scope, request.Pattern), MatchCase = request.MatchCase };
        var result = await client.SearchPathsAsync(new SearchParams { Query = query, MaxResults = request.MaxResults + 1 });
        var files = OwnFiles(result, scope);
        // The files of another root, or those that do not count, can use up the cap.
        if (result.HitCount > request.MaxResults && files.Count(filter.Allows) <= request.MaxResults) {
            files = OwnFiles(await client.SearchPathsAsync(SearchService.Uncapped(query)), scope);
        }
        return Allowed(scope, files, filter, SecretNames.CanBeFoundBy(request.Pattern));
    }

    private static async Task<FileHits> MatchPathsAsync(IndexUnitClient client, SearchScope scope, Regex regex) {
        var query = new SearchQuery { Text = FolderPattern.ForEveryFile(scope) };
        var files = OwnFiles(await client.SearchPathsAsync(SearchService.Uncapped(query)), scope);
        var matches = files.Where(file => regex.IsMatch(PathOf.Below(scope.RelativePath, file))).ToList();
        return Allowed(scope, matches, new NameFilter(FileFilter.Everything), false);
    }

    private static FileHits Allowed(SearchScope scope, List<string> files, NameFilter filter, bool searchesSecrets) {
        return new FileHits(scope, [.. files.Where(filter.Allows)], searchesSecrets || files.Exists(SecretNames.IsSecret));
    }

    private static List<string> OwnFiles(SearchPathsResult result, SearchScope scope) {
        return
        [
            .. result
                .Projects.Where(project => PathOf.AreSame(project.RootPath, scope.Root))
                .SelectMany(project => project.RelativePaths)
                .Where(scope.Covers)
                .Order(StringComparer.OrdinalIgnoreCase),
        ];
    }
}
