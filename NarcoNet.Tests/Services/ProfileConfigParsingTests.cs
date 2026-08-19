using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Parsing of the optional 'profiles:' section. A config that defines no profiles must keep
///     behaving exactly as it did before profiles existed.
/// </summary>
public class ProfileConfigParsingTests
{
    private readonly ConfigService _configService = new(NullLogger<ConfigService>.Instance, TestPaths.FromCurrentDirectory());

    private Dictionary<string, ProfileOverride> ParseProfiles(string yaml)
    {
        (_, _, Dictionary<string, ProfileOverride> profiles) = _configService.LoadYamlConfig(yaml);
        return profiles;
    }

    [Fact]
    public void A_Config_Without_Profiles_Has_None()
    {
        Assert.Empty(ParseProfiles("""
                                   syncPaths:
                                     - BepInEx/plugins
                                   exclusions:
                                     - '**/*.log'
                                   """));
    }

    [Fact]
    public void The_Shipped_Template_Defines_A_Headless_Profile()
    {
        // Fika headless clients auto-request this exact name, so a stock server must define it or
        // every headless connects as an ordinary client and warns about an unknown profile.
        Dictionary<string, ProfileOverride> profiles = ParseProfiles(ConfigService.DefaultYamlConfig);

        ProfileOverride headless = Assert.Contains("headless", profiles);
        Assert.NotEmpty(headless.ExclusionsToAdd);
    }

    [Theory]
    [InlineData("BepInEx/plugins/Fika/Fika.Headless*")]
    [InlineData("BepInEx/plugins/Fika/LICENSE-HEADLESS*")]
    public void The_Headless_Profile_Protects_Headless_Only_Files(string entry)
    {
        // These exist on the headless but not on a player-shaped server, so without them
        // 'Delete Removed Files' (on by default) deletes them and the headless can no longer host
        // raids. The full-wipe guard does not catch it — the path is populated, just missing a file.
        Dictionary<string, ProfileOverride> profiles = ParseProfiles(ConfigService.DefaultYamlConfig);

        Assert.Contains(entry, profiles["headless"].ExclusionsToAdd);
    }

    [Fact]
    public void The_Headless_Profile_Only_Adds_Exclusions()
    {
        // It must not quietly change which paths a headless syncs; that is the admin's call.
        ProfileOverride headless = ParseProfiles(ConfigService.DefaultYamlConfig)["headless"];

        Assert.Empty(headless.SyncPathsToAdd);
        Assert.Empty(headless.SyncPathsToRemove);
        Assert.Empty(headless.ExclusionsToRemove);
    }

    [Fact]
    public void The_Headless_Profile_Resolves_To_Base_Plus_Its_Own_Exclusions()
    {
        (List<SyncPath> syncPaths, List<string> exclusions, Dictionary<string, ProfileOverride> profiles) =
            _configService.LoadYamlConfig(ConfigService.DefaultYamlConfig);

        ResolvedProfile resolved = ProfileResolver.Resolve("headless", syncPaths, exclusions, profiles);

        Assert.Equal(ProfileOutcome.Applied, resolved.Outcome);

        // The profile only adds exclusions, so the sync paths are untouched.
        Assert.Equal(syncPaths, resolved.SyncPaths);

        // Everything from both lists is present...
        Assert.All(exclusions, e => Assert.Contains(e, resolved.Exclusions));
        Assert.All(profiles["headless"].ExclusionsToAdd, e => Assert.Contains(e, resolved.Exclusions));

        // ...and nothing twice. The template repeats the Fika headless entries in the profile so
        // they survive an admin trimming them from the shared list, and the resolver collapses that
        // overlap rather than serving the same pattern twice.
        Assert.Equal(resolved.Exclusions.Distinct(StringComparer.OrdinalIgnoreCase).Count(), resolved.Exclusions.Count);
        Assert.Empty(resolved.UnmatchedRemovals);
    }

    [Fact]
    public void Add_And_Remove_Are_Parsed_For_Both_Sections()
    {
        Dictionary<string, ProfileOverride> profiles = ParseProfiles("""
            syncPaths:
              - BepInEx/plugins
              - BepInEx/patchers
            exclusions:
              - BepInEx/plugins/spt
            profiles:
              headless:
                syncPaths:
                  remove:
                    - BepInEx/patchers
                  add:
                    - path: BepInEx/config
                      silent: true
                exclusions:
                  add:
                    - BepInEx/plugins/SomeUiMod
                  remove:
                    - BepInEx/plugins/spt
            """);

        ProfileOverride headless = Assert.Contains("headless", profiles);

        Assert.Equal(["BepInEx/patchers"], headless.SyncPathsToRemove);
        Assert.Equal(["BepInEx/plugins/spt"], headless.ExclusionsToRemove);
        Assert.Equal(["BepInEx/plugins/SomeUiMod"], headless.ExclusionsToAdd);

        SyncPath added = Assert.Single(headless.SyncPathsToAdd);
        Assert.Equal("BepInEx/config", added.Path);
        Assert.True(added.Silent);
    }

    [Fact]
    public void Profile_SyncPath_Additions_Accept_The_Plain_String_Form()
    {
        // Same shapes as the base syncPaths list, because they go through the same parser.
        Dictionary<string, ProfileOverride> profiles = ParseProfiles("""
            syncPaths:
              - BepInEx/plugins
            profiles:
              test:
                syncPaths:
                  add:
                    - BepInEx/config
            """);

        SyncPath added = Assert.Single(profiles["test"].SyncPathsToAdd);
        Assert.Equal("BepInEx/config", added.Path);
        Assert.True(added.Enabled);
    }

    [Fact]
    public void Profile_Lookup_Is_Case_Insensitive()
    {
        Dictionary<string, ProfileOverride> profiles = ParseProfiles("""
            syncPaths:
              - BepInEx/plugins
            profiles:
              HeadLess:
                exclusions:
                  add: ['**/*.log']
            """);

        Assert.True(profiles.ContainsKey("headless"));
    }

    [Fact]
    public void A_Profile_Section_May_Be_Empty()
    {
        Dictionary<string, ProfileOverride> profiles = ParseProfiles("""
            syncPaths:
              - BepInEx/plugins
            profiles:
              noop:
            """);

        Assert.True(Assert.Contains("noop", profiles).IsEmpty);
    }

    [Fact]
    public void Only_One_Half_Of_A_Section_Is_Required()
    {
        Dictionary<string, ProfileOverride> profiles = ParseProfiles("""
            syncPaths:
              - BepInEx/plugins
            profiles:
              headless:
                exclusions:
                  add:
                    - BepInEx/plugins/SomeUiMod
            """);

        ProfileOverride headless = profiles["headless"];
        Assert.Single(headless.ExclusionsToAdd);
        Assert.Empty(headless.ExclusionsToRemove);
        Assert.Empty(headless.SyncPathsToAdd);
        Assert.Empty(headless.SyncPathsToRemove);
    }

    [Fact]
    public void The_Reserved_Base_Name_Is_Rejected()
    {
        // 'default' would silently compete with the top-level lists.
        Exception ex = Assert.Throws<InvalidOperationException>(() => ParseProfiles("""
            syncPaths:
              - BepInEx/plugins
            profiles:
              default:
                exclusions:
                  add: ['**/*.log']
            """));

        Assert.Contains("reserved profile name", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Section_That_Is_Not_An_Object_Is_Rejected_With_Guidance()
    {
        // Easy mistake: writing the section as a bare list instead of add/remove.
        Exception ex = Assert.Throws<InvalidOperationException>(() => ParseProfiles("""
            syncPaths:
              - BepInEx/plugins
            profiles:
              headless:
                exclusions:
                  - BepInEx/plugins/SomeUiMod
            """));

        Assert.Contains("add: [...], remove: [...]", ex.Message, StringComparison.Ordinal);
    }
}
