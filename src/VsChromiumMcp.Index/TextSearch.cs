using System.Text.RegularExpressions;
using VsChromium.Protocol.Generated;
using VsChromiumMcp.Shared;

namespace VsChromiumMcp.Index;

/// <summary>What the index says about a text search.</summary>
/// <param name="Scope">What was searched.</param>
/// <param name="Files">The absolute paths of the files with a match.</param>
/// <param name="IsCut">True when the index stopped at the cap, so there can be more matches.</param>
/// <param name="SearchedFiles">How many files were searched.</param>
/// <param name="Details">The statistics of the folder when nothing was found in it, or null.</param>
internal sealed record TextHits(SearchScope Scope, IReadOnlyList<string> Files, bool IsCut, int SearchedFiles, DirectoryDetails? Details);

/// <summary>The unit of a text search, which finds the files but not their lines.</summary>
/// <param name="request">The search.</param>
/// <param name="filter">The file names to search in.</param>
/// <param name="cap">The number of matches, in all roots, at which the index stops.</param>
internal sealed class TextSearch(TextSearchRequest request, FileFilter filter, int cap) {
    private readonly NameFilter _names = new(filter);

    /// <exception cref="IndexUnavailableException">The folder cannot be searched; the message says why.</exception>
    public async Task<TextHits> RunAsync(IndexUnitClient client) {
        var scope = SearchScope.Resolve(request.Folder, client.Roots);
        var query = CreateQuery(scope);
        var result = await client.SearchCodeAsync(new SearchParams { Query = query, MaxResults = cap });
        var files = OwnFiles(result, scope);
        var searchedFiles = await CountSearchedAsync(client, scope, query, result.SearchedFileCount);
        var details = files.Count == 0 && !scope.IsFile ? await SearchService.FindDetailsAsync(client, scope) : null;
        // The count of searched files covers every root, so with several only the statistics tell that this folder has none.
        if (searchedFiles == 0 || (client.Roots.Count > 1 && details is { SearchableFilesCount: 0 })) {
            throw new IndexUnavailableException(SearchService.NothingIndexed(scope));
        }
        return new TextHits(scope, files, result.HitCount >= cap, searchedFiles, details);
    }

    private SearchQuery CreateQuery(SearchScope scope) {
        // "*" is a wildcard in the text of the indexer, with no way to escape it.
        var isEscaped = !request.Regex && request.Pattern.Contains('*');
        return new SearchQuery {
            Text = isEscaped ? Regex.Escape(request.Pattern) : request.Pattern,
            FilePathPattern = FolderPattern.ForText(scope, filter),
            MatchCase = request.MatchCase,
            MatchWholeWord = request.WholeWord,
            Regex = request.Regex || isEscaped,
        };
    }

    private List<string> OwnFiles(SearchCodeResult result, SearchScope scope) {
        return
        [
            .. result
                .Projects.Where(project => PathOf.AreSame(project.RootPath, scope.Root))
                .SelectMany(project => project.Files)
                .Select(file => file.RelativePath)
                .Where(_names.Allows)
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(file => Path.Combine(scope.Root, file)),
        ];
    }

    // The index counts the files of every root, as the path pattern applies under each.
    private async Task<int> CountSearchedAsync(IndexUnitClient client, SearchScope scope, SearchQuery query, int inAllRoots) {
        if (client.Roots.Count == 1 || inAllRoots == 0) {
            return inAllRoots;
        }
        var result = await client.SearchPathsAsync(SearchService.Uncapped(new SearchQuery { Text = query.FilePathPattern ?? "" }));
        var own = result.Projects.Where(project => PathOf.AreSame(project.RootPath, scope.Root)).SelectMany(project => project.RelativePaths);
        return Math.Min(inAllRoots, own.Count(_names.Allows));
    }
}
