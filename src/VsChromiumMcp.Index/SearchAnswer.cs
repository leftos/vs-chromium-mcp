using System.Globalization;
using System.Text;

namespace VsChromiumMcp.Index;

/// <summary>Builds the text of a search's answer.</summary>
/// <param name="updated">When the index was last updated before the search read it.</param>
/// <param name="filesChanged">True when files changed while the search ran.</param>
internal sealed class SearchAnswer(DateTimeOffset updated, bool filesChanged) {
    private readonly StringBuilder _body = new();

    /// <summary>True to say that files with secrets names are left out.</summary>
    public bool HasSecrets { get; set; }

    /// <summary>A count and its word, such as "1 file" and "2 files".</summary>
    public static string Count(int count, string singular, string plural) {
        return string.Create(CultureInfo.InvariantCulture, $"{count} {(count == 1 ? singular : plural)}");
    }

    public void AddLine(string line) {
        _body.Append(line).Append('\n');
    }

    /// <summary>Adds what is said below every answer and returns the text.</summary>
    public string Finish() {
        if (filesChanged) {
            AddLine("Files changed while this search ran, so some may be missing.");
        }
        var time = updated.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        _body.Append($"Index updated {time}. Files written in the 30 s before that, or since, may be missing; use rg for those.");
        if (HasSecrets) {
            _body.Append('\n').Append(SecretNames.Note);
        }
        return _body.ToString();
    }
}
