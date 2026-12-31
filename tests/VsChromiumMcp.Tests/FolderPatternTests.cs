using VsChromiumMcp.Index;

namespace VsChromiumMcp.Tests;

public class FolderPatternTests {
    private static readonly string[] Secrets =
    [
        ".env", ".env.*", "*.pem", "*.key", "*.pfx", "*.p12", "*.ppk", "id_rsa*", "id_ed25519*", ".credentials.json", ".dev.vars",
        ".npmrc", ".netrc", ".pypirc", "*.jks", "*.keystore", "appsettings.Local.json",
    ];

    [Theory]
    [InlineData(@"a\b", null, "/a/b/")]
    [InlineData(@"a\b", "*.cs", "/a/b/**/*.cs")]
    [InlineData(@"a\b", "*.cs; Foo.h ;", "/a/b/**/*.cs;/a/b/**/Foo.h")]
    [InlineData(@"a\b", "-*Tests.cs", "/a/b/;-/a/b/**/*Tests.cs")]
    [InlineData(@"a\b", "*.cs;- x.cs", "/a/b/**/*.cs;-/a/b/**/x.cs")]
    [InlineData("", null, "")]
    [InlineData("", "", "")]
    [InlineData("", "*.cs", "/*.cs;/*/**/*.cs")]
    [InlineData("", "-x.cs", "-/*/**/x.cs")]
    public void ForText_Folder(string relativePath, string? fileFilter, string expected) {
        var scope = new SearchScope(@"X:\repos", relativePath, false);

        Assert.Equal(WithSecrets(relativePath, expected), FolderPattern.ForText(scope, FileFilter.Parse(fileFilter)));
    }

    [Fact]
    public void ForText_File() {
        var scope = new SearchScope(@"X:\repos", @"a\x.cs", true);

        Assert.Equal("/a/x.cs", FolderPattern.ForText(scope, FileFilter.Parse(null)));
    }

    [Theory]
    [InlineData(@"a\b", "Foo", "/a/b/**/*Foo*")]
    [InlineData(@"a\b", "Foo*.cs", "/a/b/**/Foo*.cs")]
    [InlineData("", "Foo", "/*Foo*;/*/**/*Foo*")]
    [InlineData("", "Foo*.cs", "/Foo*.cs;/*/**/Foo*.cs")]
    public void ForFiles(string relativePath, string name, string expected) {
        var scope = new SearchScope(@"X:\repos", relativePath, false);

        Assert.Equal(WithSecrets(relativePath, expected), FolderPattern.ForFiles(scope, name));
    }

    [Theory]
    [InlineData(@"a\b", "/a/b/**/*")]
    [InlineData("", "/*;/*/**/*")]
    public void ForEveryFile(string relativePath, string expected) {
        Assert.Equal(expected, FolderPattern.ForEveryFile(new SearchScope(@"X:\repos", relativePath, false)));
    }

    private static string WithSecrets(string relativePath, string pattern) {
        var secrets = Secrets.Select(name => relativePath.Length == 0 ? $"-/*/**/{name}" : $"-/a/b/**/{name}");
        return string.Join(';', secrets.Prepend(pattern).Where(part => part.Length > 0));
    }

    [Theory]
    [InlineData("src/*.cs")]
    [InlineData(@"src\*.cs")]
    [InlineData("*.{cs,md}")]
    [InlineData("?.cs")]
    [InlineData("\"x.cs\"")]
    [InlineData("*.cs;-")]
    public void FileFilter_NotAFileName_IsRefused(string filter) {
        var error = Assert.Throws<IndexUnavailableException>(() => FileFilter.Parse(filter));

        Assert.Equal($"file_filter takes file names such as *.cs or -*Tests.cs, not paths; narrow the folder instead: {filter}", error.Message);
    }
}
