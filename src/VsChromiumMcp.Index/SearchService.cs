using VsChromium.Protocol.Generated;
using VsChromiumMcp.Shared;

namespace VsChromiumMcp.Index;

/// <summary>Turns a search into the text of its answer.</summary>
public sealed class SearchService {
    // The code of an error whose message is meant for the user.
    private const int RecoverableError = -32001;
    private const int NoCap = 1_000_000;

    // For the second search, when the lines of the first are too few.
    private const int MoreMatches = 100_000;
    private const int MaxFilesToRead = 5_000;

    private readonly IndexHost _host;
    private readonly IndexedRoots _roots;

    public SearchService(IndexHost host, IndexedRoots roots) {
        _host = host;
        _roots = roots;
    }

    /// <summary>Searches the text of the files under a folder.</summary>
    /// <exception cref="IndexUnavailableException">The search cannot be answered; the message says why.</exception>
    public async Task<string> SearchTextAsync(TextSearchRequest request, CancellationToken cancellationToken) {
        CheckPattern(request.Pattern);
        if (request.WholeWord && request.Regex) {
            throw new IndexUnavailableException(@"whole_word works with plain text only; in a regex, write \b on both sides");
        }
        var filter = FileFilter.Parse(request.FileFilter);
        var matcher = new LineMatcher(request.Pattern, request.Regex, request.MatchCase, request.WholeWord);
        var scope = await ResolveNowAsync(request.Folder, cancellationToken);
        if (scope.IsFile && !filter.IsEmpty) {
            throw new IndexUnavailableException($"folder is a file, so file_filter must be empty: {request.FileFilter}");
        }
        if (scope.IsFile && SecretNames.IsSecret(scope.FullPath)) {
            throw new IndexUnavailableException(SecretNames.Note);
        }
        var lines = new LineSearch(matcher, request.MaxResults, MaxFilesToRead);
        // One more than is shown, since the index stops counting near the cap.
        var found = await FindLinesAsync(new TextSearch(request, filter, request.MaxResults + 1), lines, cancellationToken);
        // Matches in other roots, in files that do not count or across a line end use up the cap without giving a line.
        if (found.Hits.IsCut && found.Searched.LineCount < request.MaxResults) {
            found = await FindLinesAsync(new TextSearch(request, filter, MoreMatches), lines, cancellationToken);
        }
        return TextAnswer.Write(found.Hits, found.Searched, request.Regex, found.Answer);
    }

    /// <summary>Searches the names of the files under a folder.</summary>
    /// <exception cref="IndexUnavailableException">The search cannot be answered; the message says why.</exception>
    public async Task<string> SearchFilesAsync(FileSearchRequest request, CancellationToken cancellationToken) {
        CheckPattern(request.Pattern);
        if (!request.Regex && request.Pattern.IndexOfAny(['/', '\\', ';', '"', '?', '{', '}']) >= 0) {
            throw new IndexUnavailableException(
                $"pattern takes one file name or a glob such as *Tests.cs, not a path; narrow the folder instead: {request.Pattern}"
            );
        }
        var regex = request.Regex ? LineMatcher.ParseRegex(request.Pattern, request.MatchCase) : null;
        if ((await ResolveNowAsync(request.Folder, cancellationToken)).IsFile) {
            throw new IndexUnavailableException($"folder must be a folder to search file names in, not a file: {request.Folder}");
        }
        var search = new FileSearch(request, regex);
        var (hits, answer) = await RunAsync(search.RunAsync, cancellationToken);
        return search.WriteAnswer(hits, answer);
    }

    /// <summary>Asks the indexer for every file, or again for a cut answer that holds too few that count.</summary>
    internal static SearchParams Uncapped(SearchQuery query) {
        return new SearchParams { Query = query, MaxResults = NoCap };
    }

    /// <summary>The message for a folder in which the index has no file to search.</summary>
    internal static string NothingIndexed(SearchScope scope) {
        return $"no indexed file matches under {scope.FullPath} (excluded by {scope.ConfigFile}, or empty); use rg";
    }

    /// <summary>The statistics of the folder of a search, or null when the index does not have the folder.</summary>
    internal static async Task<DirectoryDetails?> FindDetailsAsync(IndexUnitClient client, SearchScope scope) {
        try {
            return await client.GetDirectoryDetailsAsync(new DirectoryDetailsParams { Path = scope.FullPath });
        } catch (IndexRequestException ex) when (ex.Code == RecoverableError) {
            return null;
        }
    }

    private static void CheckPattern(string pattern) {
        if (pattern.Length == 0) {
            throw new IndexUnavailableException("pattern must not be empty");
        }
        if (pattern.AsSpan().IndexOfAny('\r', '\n') >= 0) {
            throw new IndexUnavailableException("pattern must be one line");
        }
    }

    // Refuses at once what no index can answer. The unit resolves the folder again, as the roots can change while it waits.
    private async Task<SearchScope> ResolveNowAsync(string folder, CancellationToken cancellationToken) {
        return SearchScope.Resolve(folder, await _roots.ApplyAsync(cancellationToken));
    }

    private async Task<(TextHits Hits, SearchedFiles Searched, SearchAnswer Answer)> FindLinesAsync(
        TextSearch search,
        LineSearch lines,
        CancellationToken cancellationToken
    ) {
        var (hits, answer) = await RunAsync(search.RunAsync, cancellationToken);
        // The index only names the files: their lines may have moved since it read them.
        return (hits, await lines.RunAsync(hits.Files, cancellationToken), answer);
    }

    private async Task<(T Hits, SearchAnswer Answer)> RunAsync<T>(Func<IndexUnitClient, Task<T>> search, CancellationToken cancellationToken) {
        try {
            var result = await _host.RunUnitAsync(
                async client => {
                    // Read before the first request, so the time is never later than the index the unit reads.
                    var updated = _host.Status.LastIndexUpdateUtc ?? throw new InvalidOperationException("a search ran before the first load");
                    return (Hits: await search(client), Updated: updated);
                },
                cancellationToken
            );
            return (result.Value.Hits, new SearchAnswer(result.Value.Updated, result.FilesChanged));
        } catch (IndexRequestException ex) {
            throw new IndexUnavailableException(ex.Code == RecoverableError ? ex.Message : $"the indexer failed: {ex.Message}", ex);
        }
    }
}
