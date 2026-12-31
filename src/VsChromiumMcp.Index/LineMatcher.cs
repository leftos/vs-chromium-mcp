using System.Text.RegularExpressions;

namespace VsChromiumMcp.Index;

/// <summary>Finds a text or a regular expression in single lines, with the same meaning as in the index.</summary>
internal sealed class LineMatcher {
    private readonly Regex? _regex;
    private readonly string _text;
    private readonly StringComparison _comparison;
    private readonly bool _wholeWord;

    /// <param name="text">The text to find, or a regular expression.</param>
    /// <param name="isRegex">True when the text is a regular expression.</param>
    /// <param name="matchCase">True to tell upper case from lower case.</param>
    /// <param name="wholeWord">
    /// True to find only matches with no letter, digit or underscore on either side. Not for a regular expression.
    /// </param>
    /// <exception cref="IndexUnavailableException">The regular expression is not valid without backtracking.</exception>
    public LineMatcher(string text, bool isRegex, bool matchCase, bool wholeWord) {
        _regex = isRegex ? ParseRegex(text, matchCase) : null;
        _text = text;
        _comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        _wholeWord = wholeWord;
    }

    /// <summary>Reads a regular expression as the indexer does. The message of a refusal is the one of .NET.</summary>
    /// <exception cref="IndexUnavailableException">It is not valid without backtracking.</exception>
    public static Regex ParseRegex(string pattern, bool matchCase) {
        var options = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;
        try {
            return new Regex(pattern, matchCase ? options : options | RegexOptions.IgnoreCase);
        } catch (Exception ex) when (ex is ArgumentException or NotSupportedException) {
            throw new IndexUnavailableException(ex.Message, ex);
        }
    }

    /// <summary>Returns the index of the first match in a line given without its line end, or -1.</summary>
    public int Find(string line) {
        if (_regex is not null) {
            var match = _regex.Match(line);
            return match.Success ? match.Index : -1;
        }
        var index = line.IndexOf(_text, _comparison);
        while (index >= 0 && _wholeWord && !IsWholeWord(line, index, _text.Length)) {
            index = line.IndexOf(_text, index + 1, _comparison);
        }
        return index;
    }

    private static bool IsWholeWord(string line, int index, int length) {
        var end = index + length;
        return (index == 0 || !IsWordCharacter(line[index - 1])) && (end == line.Length || !IsWordCharacter(line[end]));
    }

    private static bool IsWordCharacter(char character) {
        return char.IsLetterOrDigit(character) || character == '_';
    }
}
