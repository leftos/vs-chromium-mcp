using System.IO.Enumeration;

namespace VsChromiumMcp.Index;

/// <summary>The names of files that hold secrets, which no answer may show.</summary>
internal static class SecretNames {
    public static IReadOnlyList<string> Patterns { get; } =
    [
        ".env",
        ".env.*",
        "*.pem",
        "*.key",
        "*.pfx",
        "*.p12",
        "*.ppk",
        "id_rsa*",
        "id_ed25519*",
        ".credentials.json",
        ".dev.vars",
        ".npmrc",
        ".netrc",
        ".pypirc",
        "*.jks",
        "*.keystore",
        "appsettings.Local.json",
    ];

    /// <summary>What an answer says when it may lack files because of their names.</summary>
    public const string Note = "Files with secrets names, such as .env or *.pem, are never listed or searched.";

    // Each pattern with nothing and with a letter in place of its "*".
    private static readonly string[] Examples = [.. Patterns.SelectMany(pattern => new[] { pattern.Replace("*", ""), pattern.Replace('*', 'x') })];

    /// <summary>Says whether someone who searches for this name or glob may expect to find a secrets file.</summary>
    public static bool CanBeFoundBy(string glob) {
        var expression = glob.Contains('*') ? glob : $"*{glob}*";
        return IsSecret(glob) || Examples.Any(name => FileSystemName.MatchesSimpleExpression(expression, name, ignoreCase: true));
    }

    /// <summary>Says whether the last part of a path is the name of a secrets file, in any letter case.</summary>
    public static bool IsSecret(string path) {
        var name = Path.GetFileName(path);
        return Patterns.Any(pattern => FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true));
    }
}
