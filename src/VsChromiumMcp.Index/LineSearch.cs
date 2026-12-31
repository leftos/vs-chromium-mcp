using System.Text;

namespace VsChromiumMcp.Index;

/// <summary>A line with a match.</summary>
/// <param name="Number">Its number in the file, from 1.</param>
/// <param name="Column">The column of its first match, from 1.</param>
/// <param name="Text">Its text without the white space around it, or the part around the match when it is long.</param>
internal sealed record MatchingLine(int Number, int Column, string Text);

internal enum FileOutcome {
    Read,
    Unreadable,

    /// <summary>The file is a link to one with a secrets name, and was not read.</summary>
    Secret,
}

/// <summary>What reading a file gave.</summary>
/// <param name="Path">Its absolute path, as the index names it.</param>
/// <param name="Outcome">Whether it was read.</param>
/// <param name="Lines">Its matching lines.</param>
internal sealed record SearchedFile(string Path, FileOutcome Outcome, IReadOnlyList<MatchingLine> Lines);

/// <summary>What reading several files gave.</summary>
/// <param name="Files">The files, in the order given.</param>
/// <param name="IsCut">True when more lines match than were asked for, or files were left unread.</param>
internal sealed record SearchedFiles(IReadOnlyList<SearchedFile> Files, bool IsCut) {
    public int LineCount => Files.Sum(file => file.Lines.Count);
}

/// <summary>Finds the matching lines of files as they are on disk now.</summary>
/// <param name="matcher">What to find.</param>
/// <param name="maxLines">The most lines to return, over all files.</param>
/// <param name="maxFiles">The most files to read.</param>
internal sealed class LineSearch(LineMatcher matcher, int maxLines, int maxFiles) {
    private const int FilesAtATime = 8;
    private const int MaxLineLength = 300;
    private const int LengthBeforeMatch = 100;

    private readonly LinkTargets _links = new();

    /// <summary>Reads the files in order, until there are more lines than wanted or no more may be read.</summary>
    public async Task<SearchedFiles> RunAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken) {
        List<SearchedFile> files = [];
        var left = maxLines;
        foreach (var batch in paths.Take(maxFiles).Chunk(FilesAtATime)) {
            var read = await Task.WhenAll(batch.Select(path => Task.Run(() => Search(path, cancellationToken), cancellationToken)));
            foreach (var file in read) {
                if (file.Lines.Count > left) {
                    if (left > 0) {
                        files.Add(file with { Lines = [.. file.Lines.Take(left)] });
                    }
                    return new SearchedFiles(files, true);
                }
                left -= file.Lines.Count;
                files.Add(file);
            }
        }
        return new SearchedFiles(files, paths.Count > maxFiles);
    }

    private SearchedFile Search(string path, CancellationToken cancellationToken) {
        try {
            var target = _links.Find(path);
            return SecretNames.IsSecret(target)
                ? new SearchedFile(path, FileOutcome.Secret, [])
                : new SearchedFile(path, FileOutcome.Read, FindLines(target, cancellationToken));
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            // The answer names the file as unreadable.
            return new SearchedFile(path, FileOutcome.Unreadable, []);
        }
    }

    // One line more than wanted shows that there are more.
    private List<MatchingLine> FindLines(string path, CancellationToken cancellationToken) {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        List<MatchingLine> found = [];
        var number = 0;
        foreach (var line in ReadLines(reader)) {
            cancellationToken.ThrowIfCancellationRequested();
            number++;
            var index = matcher.Find(line);
            if (index >= 0) {
                found.Add(new MatchingLine(number, index + 1, Shorten(line, index)));
            }
            if (found.Count > maxLines) {
                break;
            }
        }
        return found;
    }

    // TextReader.ReadLine also ends a line at a lone CR, which the numbers of editors and of rg do not.
    private static IEnumerable<string> ReadLines(StreamReader reader) {
        var line = new StringBuilder();
        var buffer = new char[16 * 1024];
        while (reader.Read(buffer, 0, buffer.Length) is > 0 and var count) {
            var start = 0;
            for (int end; (end = Array.IndexOf(buffer, '\n', start, count - start)) >= 0; start = end + 1) {
                line.Append(buffer, start, end - start);
                yield return TakeLine(line);
            }
            line.Append(buffer, start, count - start);
        }
        if (line.Length > 0) {
            yield return TakeLine(line);
        }
    }

    private static string TakeLine(StringBuilder line) {
        var length = line.Length > 0 && line[^1] == '\r' ? line.Length - 1 : line.Length;
        var text = line.ToString(0, length);
        line.Clear();
        return text;
    }

    private static string Shorten(string line, int matchIndex) {
        var text = line.Trim();
        if (text.Length <= MaxLineLength) {
            return text;
        }
        var matchInText = matchIndex - (line.Length - line.TrimStart().Length);
        var start = Math.Clamp(matchInText - LengthBeforeMatch, 0, text.Length - MaxLineLength);
        return text.Substring(start, MaxLineLength).Trim();
    }
}
