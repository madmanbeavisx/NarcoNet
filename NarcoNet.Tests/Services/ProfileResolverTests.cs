using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Profile resolution decides what every client is allowed to see and download, so it is kept
///     pure and covered here in detail. The single most important property is the first test: a
///     client that asks for nothing must be served exactly what it was served before profiles
///     existed.
/// </summary>
public class ProfileResolverTests
{
    private static readonly List<SyncPath> BasePaths =
    [
        new(Path: "BepInEx/plugins", Name: "Plugins", Enabled: true, Enforced: false, Silent: false, RestartRequired: true),
        new(Path: "BepInEx/patchers", Name: "Patchers", Enabled: true, Enforced: false, Silent: false, RestartRequired: true),
    ];

    private static readonly List<string> BaseExclusions =
    [
        "BepInEx/plugins/spt",
        "**/*.log",
    ];

    private static ResolvedProfile Resolve(string? name, Dictionary<string, ProfileOverride>? profiles = null) =>
        ProfileResolver.Resolve(name, BasePaths, BaseExclusions,
            profiles == null ? null : new Dictionary<string, ProfileOverride>(profiles, ProfileResolver.NameComparer));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void No_Profile_Requested_Serves_The_Base_Configuration(string? requested)
    {
        // Pre-profile clients send nothing. They must be indistinguishable from today.
        ResolvedProfile result = Resolve(requested);

        Assert.Equal(ProfileOutcome.Base, result.Outcome);
        Assert.Equal(string.Empty, result.Name);
        Assert.Equal(BasePaths, result.SyncPaths);
        Assert.Equal(BaseExclusions, result.Exclusions);
        Assert.Empty(result.UnmatchedRemovals);
    }

    [Fact]
    public void Unknown_Profile_Falls_Back_To_Base_And_Keeps_The_Requested_Name()
    {
        // Serving base keeps an unattended container running; the name is preserved verbatim so the
        // caller can quote the typo back to the admin.
        ResolvedProfile result = Resolve("headles", new Dictionary<string, ProfileOverride>
        {
            ["headless"] = new() { ExclusionsToAdd = ["BepInEx/plugins/SomeUiMod"] },
        });

        Assert.Equal(ProfileOutcome.UnknownFallback, result.Outcome);
        Assert.Equal("headles", result.Name);
        Assert.Equal(BasePaths, result.SyncPaths);
        Assert.Equal(BaseExclusions, result.Exclusions);
    }

    [Fact]
    public void Profile_Names_Are_Case_Insensitive_And_Trimmed()
    {
        ResolvedProfile result = Resolve("  HeadLess  ", new Dictionary<string, ProfileOverride>
        {
            ["headless"] = new() { ExclusionsToAdd = ["BepInEx/plugins/SomeUiMod"] },
        });

        Assert.Equal(ProfileOutcome.Applied, result.Outcome);
        Assert.Contains("BepInEx/plugins/SomeUiMod", result.Exclusions);
    }

    [Fact]
    public void Exclusions_Are_Inherited_Then_Added_And_Removed()
    {
        ResolvedProfile result = Resolve("headless", new Dictionary<string, ProfileOverride>
        {
            ["headless"] = new()
            {
                ExclusionsToAdd = ["BepInEx/plugins/SomeUiMod"],
                ExclusionsToRemove = ["BepInEx/plugins/spt"],
            },
        });

        Assert.Equal(["**/*.log", "BepInEx/plugins/SomeUiMod"], result.Exclusions);
        Assert.Empty(result.UnmatchedRemovals);
    }

    [Fact]
    public void Sync_Paths_Can_Be_Removed_For_A_Profile()
    {
        ResolvedProfile result = Resolve("headless", new Dictionary<string, ProfileOverride>
        {
            ["headless"] = new() { SyncPathsToRemove = ["BepInEx/patchers"] },
        });

        Assert.Single(result.SyncPaths);
        Assert.Equal("BepInEx/plugins", result.SyncPaths[0].Path);
    }

    [Fact]
    public void Adding_An_Existing_Path_Overrides_Its_Attributes_In_Place()
    {
        // This is how a profile changes flags (e.g. silent for a headless) without extra syntax.
        var overridden = new SyncPath(Path: "BepInEx/plugins", Name: "Plugins", Enabled: true,
            Enforced: true, Silent: true, RestartRequired: false);

        ResolvedProfile result = Resolve("headless", new Dictionary<string, ProfileOverride>
        {
            ["headless"] = new() { SyncPathsToAdd = [overridden] },
        });

        Assert.Equal(2, result.SyncPaths.Count);
        // Replaced in place: order must not shuffle between profiles.
        Assert.Equal("BepInEx/plugins", result.SyncPaths[0].Path);
        Assert.True(result.SyncPaths[0].Silent);
        Assert.True(result.SyncPaths[0].Enforced);
        Assert.False(result.SyncPaths[0].RestartRequired);
        Assert.Equal("BepInEx/patchers", result.SyncPaths[1].Path);
    }

    [Fact]
    public void Adding_A_New_Path_Appends_It()
    {
        var extra = new SyncPath(Path: "BepInEx/config", Name: "Config");

        ResolvedProfile result = Resolve("test", new Dictionary<string, ProfileOverride>
        {
            ["test"] = new() { SyncPathsToAdd = [extra] },
        });

        Assert.Equal(3, result.SyncPaths.Count);
        Assert.Equal("BepInEx/config", result.SyncPaths[2].Path);
    }

    [Theory]
    [InlineData(@"BepInEx\patchers")]
    [InlineData("BepInEx/patchers/")]
    [InlineData("bepinex/PATCHERS")]
    public void Path_Removal_Ignores_Separator_Case_And_Trailing_Slash(string spelling)
    {
        ResolvedProfile result = Resolve("headless", new Dictionary<string, ProfileOverride>
        {
            ["headless"] = new() { SyncPathsToRemove = [spelling] },
        });

        Assert.DoesNotContain(result.SyncPaths, sp => sp.Path == "BepInEx/patchers");
        Assert.Empty(result.UnmatchedRemovals);
    }

    [Fact]
    public void Removals_That_Match_Nothing_Are_Reported()
    {
        // The main typo detector: a removal that quietly did nothing is otherwise invisible.
        ResolvedProfile result = Resolve("headless", new Dictionary<string, ProfileOverride>
        {
            ["headless"] = new()
            {
                SyncPathsToRemove = ["BepInEx/nope"],
                ExclusionsToRemove = ["**/*.nope"],
            },
        });

        Assert.Equal(2, result.UnmatchedRemovals.Count);
        Assert.Contains(result.UnmatchedRemovals, m => m.Contains("BepInEx/nope", StringComparison.Ordinal));
        Assert.Contains(result.UnmatchedRemovals, m => m.Contains("**/*.nope", StringComparison.Ordinal));
    }

    [Fact]
    public void Duplicate_Exclusion_Additions_Are_Not_Repeated()
    {
        ResolvedProfile result = Resolve("headless", new Dictionary<string, ProfileOverride>
        {
            ["headless"] = new() { ExclusionsToAdd = ["**/*.log", "BepInEx/plugins/SomeUiMod"] },
        });

        Assert.Single(result.Exclusions, e => e == "**/*.log");
        Assert.Equal(3, result.Exclusions.Count);
    }

    [Fact]
    public void Removal_Is_Applied_Before_Addition()
    {
        // Lets a profile re-add an entry with different attributes by removing then adding, and
        // makes the outcome independent of the order the two lists happen to be written in.
        var readded = new SyncPath(Path: "BepInEx/patchers", Name: "Patchers", Silent: true);

        ResolvedProfile result = Resolve("headless", new Dictionary<string, ProfileOverride>
        {
            ["headless"] = new()
            {
                SyncPathsToRemove = ["BepInEx/patchers"],
                SyncPathsToAdd = [readded],
            },
        });

        Assert.Equal(2, result.SyncPaths.Count);
        Assert.True(result.SyncPaths.Single(sp => sp.Path == "BepInEx/patchers").Silent);
    }

    [Fact]
    public void An_Empty_Profile_Is_Equivalent_To_The_Base()
    {
        ResolvedProfile result = Resolve("noop", new Dictionary<string, ProfileOverride>
        {
            ["noop"] = new(),
        });

        Assert.Equal(ProfileOutcome.Applied, result.Outcome);
        Assert.Equal(BasePaths, result.SyncPaths);
        Assert.Equal(BaseExclusions, result.Exclusions);
    }

    [Fact]
    public void A_Profile_May_Exclude_Everything()
    {
        // Legitimate: an admin may want a client that syncs nothing. Must resolve, not throw.
        ResolvedProfile result = Resolve("nosync", new Dictionary<string, ProfileOverride>
        {
            ["nosync"] = new() { SyncPathsToRemove = ["BepInEx/plugins", "BepInEx/patchers"] },
        });

        Assert.Empty(result.SyncPaths);
        Assert.Empty(result.UnmatchedRemovals);
    }

    [Fact]
    public void Resolution_Does_Not_Mutate_The_Base_Lists()
    {
        // The base lists are shared across every request; a profile must never leak into them.
        var basePaths = new List<SyncPath>(BasePaths);
        var baseExclusions = new List<string>(BaseExclusions);

        ProfileResolver.Resolve("headless", basePaths, baseExclusions,
            new Dictionary<string, ProfileOverride>(ProfileResolver.NameComparer)
            {
                ["headless"] = new()
                {
                    SyncPathsToRemove = ["BepInEx/patchers"],
                    ExclusionsToAdd = ["BepInEx/plugins/SomeUiMod"],
                },
            });

        Assert.Equal(BasePaths, basePaths);
        Assert.Equal(BaseExclusions, baseExclusions);
    }

    [Fact]
    public void Null_Profile_Dictionary_Is_Treated_As_No_Profiles_Defined()
    {
        ResolvedProfile result = Resolve("headless");

        Assert.Equal(ProfileOutcome.UnknownFallback, result.Outcome);
        Assert.Equal(BasePaths, result.SyncPaths);
    }
}
