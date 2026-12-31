using VsChromiumMcp.Index;

namespace VsChromiumMcp.Tests;

public class LineMatcherTests {
    [Theory]
    [InlineData("needle", "a Needle here", false, false, 2)]
    [InlineData("needle", "a Needle here", true, false, -1)]
    [InlineData("a.c", "abc a.c", false, false, 4)]
    [InlineData("int*", "  int* p;", false, false, 2)]
    [InlineData("foo", "food foo_ foo2 (foo)", false, true, 16)]
    [InlineData("foo", "food foo_ foo2", false, true, -1)]
    [InlineData("foo", "foo", false, true, 0)]
    [InlineData("-x", "a-x -x", false, true, 4)]
    [InlineData("foo", "", false, false, -1)]
    public void Find_Text(string text, string line, bool matchCase, bool wholeWord, int expected) {
        Assert.Equal(expected, new LineMatcher(text, isRegex: false, matchCase, wholeWord).Find(line));
    }

    [Theory]
    [InlineData("f.o$", "foo fxo", false, 4)]
    [InlineData("^foo", "a foo", false, -1)]
    [InlineData("FOO", "foo", false, 0)]
    [InlineData("FOO", "foo", true, -1)]
    [InlineData(@"\bfo+\b", "food foo", false, 5)]
    [InlineData("", "", false, 0)]
    public void Find_Regex(string pattern, string line, bool matchCase, int expected) {
        Assert.Equal(expected, new LineMatcher(pattern, isRegex: true, matchCase, wholeWord: false).Find(line));
    }

    [Theory]
    [InlineData("a(?=b)")]
    [InlineData(@"(a)\1")]
    [InlineData("(a")]
    public void Regex_NotValidWithoutBacktracking_IsRefusedWithTheMessageOfTheEngine(string pattern) {
        var error = Assert.Throws<IndexUnavailableException>(() => new LineMatcher(pattern, isRegex: true, false, false));

        Assert.NotNull(error.InnerException);
        Assert.Equal(error.InnerException.Message, error.Message);
    }
}
