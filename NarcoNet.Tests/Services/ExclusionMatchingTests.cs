using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Exclusion patterns are the only thing standing between a headless client and a pile of mods it
///     cannot use, and a pattern that quietly matches nothing looks exactly like a pattern that works.
///     These pin the ways one can fail to match.
/// </summary>
public class ExclusionMatchingTests
{
    private static bool Matches(string pattern, string path) =>
        Glob.CreateNoEnd(pattern).IsMatch(path);

    [Theory]
    [InlineData("BepInEx/plugins/SomeMod", "BepInEx/plugins/SomeMod/file.dll")]
    [InlineData("BepInEx/plugins/SomeMod.dll", "BepInEx/plugins/SomeMod.dll")]
    [InlineData("**/*.log", "BepInEx/plugins/whatever/run.log")]
    [InlineData("BepInEx/plugins/*/logs", "BepInEx/plugins/Mod/logs")]
    public void Ordinary_Patterns_Match(string pattern, string path)
    {
        Assert.True(Matches(pattern, path));
    }

    [Theory]
    // Written with a capital P in the shipped headless list; the real path is lowercase, and this
    // silently excluded nothing for as long as it has existed.
    [InlineData("BepInEx/Plugins/NerfBotGrenades.dll", "BepInEx/plugins/NerfBotGrenades.dll")]
    // Windows paths are case-insensitive, so an admin transcribing a folder name by eye can easily
    // differ in case from what the server actually reports.
    [InlineData("BepInEx/plugins/somemod", "BepInEx/plugins/SomeMod/file.dll")]
    [InlineData("BepInEx/PLUGINS/SomeMod", "BepInEx/plugins/SomeMod/file.dll")]
    public void Case_Differences_Still_Match(string pattern, string path)
    {
        Assert.True(Matches(pattern, path));
    }

    [Theory]
    [InlineData("BepInEx/plugins/SomeMod", "BepInEx/plugins/OtherMod/file.dll")]
    [InlineData("BepInEx/plugins/*/logs", "BepInEx/plugins/Mod/nested/logs")]
    public void Unrelated_Paths_Do_Not_Match(string pattern, string path)
    {
        Assert.False(Matches(pattern, path));
    }

    [Theory]
    [InlineData("BepInEx/plugins/spt", "BepInEx/plugins/SPTHelloWorld/file.dll")]
    [InlineData("BepInEx/plugins/spt", "BepInEx/plugins/SPTTest.dll")]
    public void A_Sibling_Sharing_The_Prefix_Is_A_Different_Path(string pattern, string path)
    {
        Assert.False(Matches(pattern, path));
    }

    [Fact]
    public void Covering_Every_Name_Starting_With_It_Takes_Two_Entries()
    {
        // '*' is one or more characters and never crosses a separator, so the star form covers the
        // siblings and the bare form covers the folder.
        Assert.True(Matches("BepInEx/plugins/spt*", "BepInEx/plugins/SPTHelloWorld/file.dll"));
        Assert.False(Matches("BepInEx/plugins/spt*", "BepInEx/plugins/spt/SPT.Custom.dll"));
        Assert.True(Matches("BepInEx/plugins/spt", "BepInEx/plugins/spt/SPT.Custom.dll"));
    }

    [Fact]
    public void A_Renamed_Mod_Folder_Needs_Its_Own_Entry()
    {
        // Mod authors add vendor prefixes: DynamicMaps became mpstark-dynamicmaps, and the old
        // pattern stopped matching — which put the client plugin on headless machines. Case
        // insensitivity does not save you here; only listing the new name does.
        const string oldPattern = "BepInEx/plugins/DynamicMaps";
        const string newPath = "BepInEx/plugins/mpstark-dynamicmaps/DynamicMaps.dll";

        Assert.False(Matches(oldPattern, newPath));
        Assert.True(Matches("BepInEx/plugins/mpstark-dynamicmaps", newPath));
    }
}
