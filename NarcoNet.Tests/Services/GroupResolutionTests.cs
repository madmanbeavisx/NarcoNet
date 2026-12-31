using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>What a player is served once the server knows which group they are in.</summary>
public class GroupResolutionTests
{
    private const string Tool = "BepInEx/plugins/AdminTool";

    private static readonly PlayerIdentity Ordinary = new(null, true);
    private static readonly PlayerIdentity Admin = new("admin", true);

    private static NarcoNetConfig Config(Dictionary<string, ProfileOverride>? profiles = null, params string[] syncPaths) => new()
    {
        SyncPaths = [.. new[] { "BepInEx/plugins" }.Concat(syncPaths).Select(path => new SyncPath(path))],
        Exclusions = ["**/*.log"],
        FirstTime = [new FirstTimeRule("a.json"), new FirstTimeRule("b.json")],
        Profiles = profiles ?? new Dictionary<string, ProfileOverride>(StringComparer.OrdinalIgnoreCase)
        {
            ["headless"] = new() { ExclusionsToAdd = ["ui"] },
            ["streamer"] = new() { ExclusionsToAdd = ["music"] },
            ["admin"] = new() { FikaAdmins = true, Only = [Tool] },
        },
    };

    [Fact]
    public void Headless_Wins_When_It_Is_Asked_For()
    {
        ResolvedProfile resolved = ProfileResolver.Resolve("Headless", Admin, Config());

        Assert.Equal(ProfileOutcome.Applied, resolved.Outcome);
        Assert.Contains("ui", resolved.Exclusions);
        Assert.True(resolved.IsWithheld(Tool));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("streamer")]
    [InlineData("nonsense")]
    public void The_Players_Group_Comes_Before_A_Requested_Profile(string? requested)
    {
        ResolvedProfile resolved = ProfileResolver.Resolve(requested, Admin, Config());

        Assert.Equal(("admin", ProfileOutcome.Applied), (resolved.Name, resolved.Outcome));
        Assert.True(resolved.PlayerKnown);
        Assert.False(resolved.IsWithheld(Tool));
    }

    [Fact]
    public void A_Requested_Profile_That_Is_Not_A_Group_Still_Works()
    {
        ResolvedProfile resolved = ProfileResolver.Resolve("streamer", Ordinary, Config());

        Assert.Equal(ProfileOutcome.Applied, resolved.Outcome);
        Assert.True(resolved.IsWithheld(Tool));
    }

    [Fact]
    public void Everyone_Else_Gets_The_Base()
    {
        ResolvedProfile resolved = ProfileResolver.Resolve(null, new PlayerIdentity(null, false), Config());

        Assert.Equal(ProfileOutcome.Base, resolved.Outcome);
        Assert.False(resolved.PlayerKnown);
    }

    [Fact]
    public void A_Group_Cannot_Be_Asked_For()
    {
        ResolvedProfile resolved = ProfileResolver.Resolve("admin", Ordinary, Config());

        Assert.Equal(ProfileOutcome.UnknownFallback, resolved.Outcome);
        Assert.True(resolved.IsWithheld(Tool));
    }

    [Fact]
    public void A_Refused_Name_Uses_The_Base_Cache()
    {
        Assert.Equal("(base)", ProfileResolver.Resolve("admin", Ordinary, Config()).CacheKey);
        Assert.Equal("admin", ProfileResolver.Resolve(null, Admin, Config()).CacheKey);
    }

    [Fact]
    public void Another_Groups_Files_Are_Withheld()
    {
        ResolvedProfile resolved = ProfileResolver.Resolve(null, Ordinary, Config());

        Assert.True(resolved.IsWithheld($"{Tool}/Tool.dll"));
        Assert.True(resolved.IsWithheld("bepinex/PLUGINS/admintool/tool.dll"));
        Assert.False(resolved.IsWithheld($"{Tool}Kit/Tool.dll"));

        // The exclusion list goes to clients, so it must not name them.
        Assert.DoesNotContain(resolved.Exclusions, exclusion => exclusion.Contains("AdminTool"));
    }

    [Fact]
    public void A_File_In_Both_Groups_Is_Not_Withheld()
    {
        NarcoNetConfig config = Config(new Dictionary<string, ProfileOverride>
        {
            ["admin"] = new() { FikaAdmins = true, Only = [Tool] },
            ["helpers"] = new() { Members = ["x"], Only = [$"{Tool}/Shared.dll"] },
        });

        ResolvedProfile helper = ProfileResolver.Resolve(null, new PlayerIdentity("helpers", true), config);

        Assert.False(helper.IsWithheld($"{Tool}/Shared.dll"));
        Assert.True(helper.IsWithheld($"{Tool}/Tool.dll"));
    }

    [Fact]
    public void A_Sync_Path_Inside_Another_Groups_Files_Is_Dropped()
    {
        NarcoNetConfig config = Config(null, Tool, $"{Tool}/Tool.dll");

        Assert.Equal(["BepInEx/plugins"], ProfileResolver.Resolve(null, Ordinary, config).SyncPaths.Select(sp => sp.Path));
        Assert.Equal(3, ProfileResolver.Resolve(null, Admin, config).SyncPaths.Count);
    }

    [Fact]
    public void A_Profile_Changes_The_First_Time_Rules()
    {
        NarcoNetConfig config = Config(new Dictionary<string, ProfileOverride>
        {
            ["admin"] = new()
            {
                FikaAdmins = true,
                FirstTimeToAdd = [new FirstTimeRule("B.json", 3), new FirstTimeRule("c.json")],
                FirstTimeToRemove = ["a.json", "typo.json"],
            },
        });

        ResolvedProfile admin = ProfileResolver.Resolve(null, Admin, config);

        Assert.Equal([new FirstTimeRule("B.json", 3), new FirstTimeRule("c.json")], admin.FirstTime);
        Assert.Contains(admin.UnmatchedRemovals, removal => removal.Contains("typo.json"));
        Assert.Equal(config.FirstTime, ProfileResolver.Resolve(null, Ordinary, config).FirstTime);
    }
}
