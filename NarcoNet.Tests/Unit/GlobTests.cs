using System.Text.RegularExpressions;

using NarcoNet.Utilities;

namespace NarcoNet.Tests.Unit;

public class GlobTests
{
    [Theory]
    [InlineData("*.dll", "foo.dll", true)]
    [InlineData("*.dll", "dir/foo.dll", false)]
    public void SingleWildcard_MatchesSingleSegment(string pattern, string input, bool expected)
    {
        Regex regex = Glob.Create(pattern);
        Assert.Equal(expected, regex.IsMatch(input));
    }

    [Theory]
    [InlineData("**/*.dll", "dir/foo.dll", true)]
    [InlineData("**/*.dll", "deep/nested/foo.dll", true)]
    [InlineData("**/*.dll", "foo.dll", true)]
    public void RecursiveWildcard_MatchesAnyDepth(string pattern, string input, bool expected)
    {
        Regex regex = Glob.Create(pattern);
        Assert.Equal(expected, regex.IsMatch(input));
    }

    [Fact]
    public void CreateNoEnd_DirectoryPrefix_MatchesFilesInside()
    {
        Regex regex = Glob.CreateNoEnd("../BepInEx/plugins/spt");
        Assert.Matches(regex, "../BepInEx/plugins/spt/core.dll");
        Assert.Matches(regex, "../BepInEx/plugins/spt");
    }

    [Fact]
    public void Create_DirectoryPrefix_DoesNotMatchExtension()
    {
        Regex regex = Glob.Create("foo");
        Assert.Matches(regex, "foo");
        Assert.DoesNotMatch(regex, "foobar");
    }

    [Fact]
    public void CreateNoEnd_DirectoryPrefix_StopsAtASegmentBoundary()
    {
        Regex regex = Glob.CreateNoEnd("foo");
        Assert.Matches(regex, "foo");
        Assert.Matches(regex, "foo/bar.dll");
        Assert.DoesNotMatch(regex, "foobar");
    }

    [Fact]
    public void CreateNoEnd_Star_TakesTheRestOfTheSegment()
    {
        Regex regex = Glob.CreateNoEnd("foo*");
        Assert.Matches(regex, "foobar");
        Assert.Matches(regex, "foobar/thing.dll");
        Assert.DoesNotMatch(regex, "foo/bar.dll");
    }

    [Theory]
    [InlineData("**/cache/", "foo/cache/bar.txt", true)]
    [InlineData("**/cache/", "cache/bar.txt", true)]
    public void TrailingSlash_MatchesDirectoryContents(string pattern, string input, bool expected)
    {
        Regex regex = Glob.Create(pattern);
        Assert.Equal(expected, regex.IsMatch(input));
    }

    [Theory]
    [InlineData("*.log", "test.log", true)]
    [InlineData("*.log", "xlog", false)]
    public void DotEscaping_DotsAreLiteral(string pattern, string input, bool expected)
    {
        Regex regex = Glob.Create(pattern);
        Assert.Equal(expected, regex.IsMatch(input));
    }

    [Theory]
    [InlineData("**/*.log", "debug.log", true)]
    [InlineData("**/*.log", "logs/debug.log", true)]
    [InlineData("**/cache/**", "foo/cache/bar.txt", true)]
    [InlineData("**/*.nosync", "mods/test.nosync", true)]
    [InlineData("**/*.nosync", "test.nosync", true)]
    public void RealConfigPatterns_MatchExpected(string pattern, string input, bool expected)
    {
        Regex regex = Glob.Create(pattern);
        Assert.Equal(expected, regex.IsMatch(input));
    }

    /// <summary>
    ///     Punctuation a mod folder is genuinely named with. The shared corpus
    ///     (testdata/glob-conformance.json) owns the matching behaviour; this checks the patterns
    ///     compile at all, which is the half that used to throw at config load.
    /// </summary>
    [Theory]
    [InlineData("BepInEx/plugins/C++Stuff")]
    [InlineData("BepInEx/plugins/Mod (1)")]
    [InlineData("BepInEx/plugins/Mod [beta]")]
    [InlineData("BepInEx/plugins/mod{2}")]
    [InlineData("BepInEx/plugins/a^b")]
    [InlineData("BepInEx/plugins/$dir")]
    [InlineData("BepInEx/plugins/ab?.dll")]
    [InlineData("BepInEx/plugins/x|y")]
    public void PunctuationInPattern_Compiles(string pattern)
    {
        Regex regex = Glob.CreateNoEnd(pattern);
        Assert.Matches(regex, pattern);
    }

    /// <summary>
    ///     Patterns use forward slashes and paths are normalised to them before matching, so a
    ///     backslash can never match. Escaping it to a literal would turn a typo into an exclusion
    ///     that silently covers nothing, which is indistinguishable from one that works.
    /// </summary>
    [Theory]
    [InlineData(@"BepInEx\plugins")]
    [InlineData(@"BepInEx\plugins\*.dll")]
    public void BackslashInPattern_IsRejected(string pattern)
    {
        Assert.Throws<ArgumentException>(() => Glob.CreateNoEnd(pattern));
        Assert.Throws<ArgumentException>(() => Glob.Create(pattern));
    }
}
