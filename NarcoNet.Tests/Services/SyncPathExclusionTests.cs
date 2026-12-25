using System.Text.RegularExpressions;

using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Exclusions may be written on the sync path they belong to, instead of in the shared list far
///     below it. They are anchored to that path, so what their position promises is what they do,
///     and flattened into the one exclusion list everything else works with.
/// </summary>
public class SyncPathExclusionTests
{
    private readonly ConfigService _configService =
        new(NullLogger<ConfigService>.Instance, TestPaths.FromCurrentDirectory());

    private List<string> Exclusions(string yaml) => _configService.LoadYamlConfig(yaml).Item2;

    [Fact]
    public void An_Exclusion_On_A_Sync_Path_Is_Anchored_To_It()
    {
        List<string> exclusions = Exclusions("""
                                            syncPaths:
                                              - path: SPT_Runtime/user/mods
                                                exclusions:
                                                  - NarcoNet-Server/data
                                            exclusions: []
                                            """);

        Assert.Equal(["SPT_Runtime/user/mods/NarcoNet-Server/data"], exclusions);
    }

    [Fact]
    public void A_Pattern_Cannot_Escape_The_Path_It_Is_Written_On()
    {
        // The whole point of writing it here: '**/logs' means the server mods' logs, not everyone's.
        List<string> exclusions = Exclusions("""
                                             syncPaths:
                                               - path: SPT_Runtime/user/mods
                                                 exclusions:
                                                   - "**/logs"
                                             exclusions: []
                                             """);

        Assert.Equal(["SPT_Runtime/user/mods/**/logs"], exclusions);

        Regex pattern = Glob.CreateNoEnd(exclusions[0]);

        // '**' keeps meaning "at any depth" — it just cannot start above the sync path.
        Assert.Matches(pattern, "SPT_Runtime/user/mods/mod1/logs");
        Assert.Matches(pattern, "SPT_Runtime/user/mods/mod1/src/logs");
        Assert.Matches(pattern, "SPT_Runtime/user/mods/mod1/logs/today.txt");
        Assert.Matches(pattern, "SPT_Runtime/user/mods/logs");

        Assert.DoesNotMatch(pattern, "BepInEx/plugins/SomeMod/logs/a.log");
    }

    [Fact]
    public void Anchoring_Does_Not_Change_What_A_Pattern_Means_Inside_The_Path()
    {
        // Same pattern written in the shared list: identical once the sync path is in front of it.
        Regex scoped = Glob.CreateNoEnd(Exclusions("""
                                                   syncPaths:
                                                     - path: SPT_Runtime/user/mods
                                                       exclusions:
                                                         - "**/logs"
                                                   exclusions: []
                                                   """)[0]);

        Regex shared = Glob.CreateNoEnd("SPT_Runtime/user/mods/**/logs");

        Assert.Equal(shared.ToString(), scoped.ToString());
    }

    [Fact]
    public void A_Pattern_Already_Spelled_In_Full_Is_Left_Alone()
    {
        // Both spellings work, so moving an entry out of the shared list needs no rewriting.
        List<string> exclusions = Exclusions("""
                                             syncPaths:
                                               - path: SPT_Runtime/user/mods
                                                 exclusions:
                                                   - SPT_Runtime/user/mods/fika-server/cache
                                             exclusions: []
                                             """);

        Assert.Equal(["SPT_Runtime/user/mods/fika-server/cache"], exclusions);
    }

    [Fact]
    public void A_Sibling_Directory_Is_Not_Mistaken_For_The_Path()
    {
        // 'SPT_Runtime/user/modsBackup' shares a prefix with the sync path but is not inside it.
        List<string> exclusions = Exclusions("""
                                             syncPaths:
                                               - path: SPT_Runtime/user/mods
                                                 exclusions:
                                                   - SPT_Runtime/user/modsBackup
                                             exclusions: []
                                             """);

        Assert.Equal(["SPT_Runtime/user/mods/SPT_Runtime/user/modsBackup"], exclusions);
    }

    [Fact]
    public void Scoped_Exclusions_Join_The_Shared_List()
    {
        List<string> exclusions = Exclusions("""
                                             syncPaths:
                                               - path: BepInEx/plugins
                                                 exclusions:
                                                   - SAIN/BotTypes.json
                                             exclusions:
                                               - "**/*.log"
                                             """);

        Assert.Equal(["**/*.log", "BepInEx/plugins/SAIN/BotTypes.json"], exclusions);
    }

    [Fact]
    public void An_Entry_The_Shared_List_Already_Has_Is_Not_Repeated()
    {
        List<string> exclusions = Exclusions("""
                                             syncPaths:
                                               - path: BepInEx/plugins
                                                 exclusions:
                                                   - spt
                                             exclusions:
                                               - BepInEx/plugins/spt
                                             """);

        Assert.Equal(["BepInEx/plugins/spt"], exclusions);
    }

    [Fact]
    public void A_Plain_String_Sync_Path_Still_Parses()
    {
        (List<SyncPath> syncPaths, List<string> exclusions, _) = _configService.LoadYamlConfig("""
            syncPaths:
              - BepInEx/plugins
            exclusions: []
            """);

        Assert.Equal("BepInEx/plugins", Assert.Single(syncPaths).Path);
        Assert.Empty(exclusions);
    }

    [Fact]
    public void A_Profile_Can_Add_A_Sync_Path_Carrying_Its_Own_Exclusions()
    {
        (_, _, Dictionary<string, ProfileOverride> profiles) = _configService.LoadYamlConfig("""
            syncPaths: []
            exclusions: []
            profiles:
              headless:
                syncPaths:
                  add:
                    - path: SPT_Runtime/user/mods
                      exclusions:
                        - mpstark-dynamicmaps
            """);

        ProfileOverride headless = profiles["headless"];
        Assert.Equal("SPT_Runtime/user/mods", Assert.Single(headless.SyncPathsToAdd).Path);
        Assert.Equal(["SPT_Runtime/user/mods/mpstark-dynamicmaps"], headless.ExclusionsToAdd);
    }

    [Fact]
    public void An_Exclusions_Entry_That_Is_Not_A_List_Is_Refused()
    {
        // Silently ignoring it would serve the files it was meant to hold back.
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Exclusions("""
            syncPaths:
              - path: SPT_Runtime/user/mods
                exclusions: NarcoNet-Server/data
            exclusions: []
            """));

        Assert.Contains("SPT_Runtime/user/mods", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Shipped_Template_Anchors_Its_Own_Example()
    {
        // The template documents the feature on the server mods entry, which is commented out. It has
        // to work once an admin takes the '# ' off every line of it.
        string template = ConfigService.DefaultYamlConfig.ReplaceLineEndings("\n");
        int start = template.IndexOf("  # - name: \"(Optional) Server mods\"", StringComparison.Ordinal);
        int end = template.IndexOf("\n\n", start, StringComparison.Ordinal);
        string uncommented = template[..start]
                             + Regex.Replace(template[start..end], "^  # ", "  ", RegexOptions.Multiline)
                             + template[end..];

        (List<SyncPath> syncPaths, List<string> exclusions, _) = _configService.LoadYamlConfig(uncommented);

        Assert.Contains(syncPaths, sp => sp.Path == "SPT_Runtime/user/mods" && !sp.Enabled);
        Assert.Contains("SPT_Runtime/user/mods/NarcoNet-Server/data", exclusions);
        Assert.Contains("SPT_Runtime/user/mods/NarcoNet-Server/config.*.bak", exclusions);
    }
}
