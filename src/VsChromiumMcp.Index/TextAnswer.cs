namespace VsChromiumMcp.Index;

/// <summary>Writes the answer of a text search.</summary>
internal static class TextAnswer {
    public static string Write(TextHits hits, SearchedFiles searched, bool isRegex, SearchAnswer answer) {
        var withLines = searched.Files.Where(file => file.Lines.Count > 0).ToList();
        answer.AddLine(FirstLine(hits, searched, withLines));
        foreach (var file in withLines) {
            answer.AddLine(file.Path);
            foreach (var line in file.Lines) {
                answer.AddLine($"{line.Number}:{line.Column}: {line.Text}");
            }
            answer.AddLine("");
        }
        var withoutLines = searched.Files.Where(file => file.Lines.Count == 0).ToList();
        foreach (var file in withoutLines) {
            AddFileWithoutLines(file, isRegex, answer);
        }
        if (isRegex) {
            AddUnmatchedCount(withoutLines.Count(file => file.Outcome == FileOutcome.Read), answer);
        }
        AddNotSearched(hits, answer);
        return answer.Finish();
    }

    private static string FirstLine(TextHits hits, SearchedFiles searched, List<SearchedFile> withLines) {
        var count = searched.LineCount;
        var isCut = hits.IsCut || searched.IsCut;
        var lines = SearchAnswer.Count(count, "matching line", "matching lines");
        var searchedFiles = $"{SearchAnswer.Count(hits.SearchedFiles, "file", "files")} searched under {hits.Scope.FullPath}";
        if (isCut && count == 0) {
            var read = SearchAnswer.Count(searched.Files.Count, "file", "files");
            return $"No matching line in the first {read}, more exist; narrow the folder or the file filter. {searchedFiles}";
        }
        return isCut
            ? $"First {lines}, more exist; narrow the folder or the file filter. {searchedFiles}"
            : $"{lines} in {SearchAnswer.Count(withLines.Count, "file", "files")}, {searchedFiles}";
    }

    private static void AddFileWithoutLines(SearchedFile file, bool isRegex, SearchAnswer answer) {
        switch (file.Outcome) {
            case FileOutcome.Read when !isRegex:
                answer.AddLine($"Changed since it was indexed, no match now: {file.Path}");
                break;
            case FileOutcome.Unreadable:
                answer.AddLine($"Could not read: {file.Path}");
                break;
            case FileOutcome.Secret:
                answer.HasSecrets = true;
                break;
        }
    }

    // In the index a regular expression also matches across lines, so such a file need not have changed.
    private static void AddUnmatchedCount(int count, SearchAnswer answer) {
        if (count == 1) {
            answer.AddLine("1 file matches only across a line end, or changed since it was indexed; no lines are shown for it.");
        } else if (count > 1) {
            var files = SearchAnswer.Count(count, "file", "files");
            answer.AddLine($"{files} match only across a line end, or changed since they were indexed; no lines are shown for them.");
        }
    }

    private static void AddNotSearched(TextHits hits, SearchAnswer answer) {
        if (hits.Details is not { } details) {
            return;
        }
        var notSearched = details.FileCount - details.SearchableFilesCount;
        if (notSearched > 0) {
            var counts = $"{notSearched} of {details.FileCount}";
            answer.AddLine($"{counts} files here are not text-searched: binary, or excluded by {hits.Scope.ConfigFile}");
        }
    }
}
