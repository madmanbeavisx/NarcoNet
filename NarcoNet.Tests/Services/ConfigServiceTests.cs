using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Tests for the server-side ConfigService
///     YAML template should be valid and parsable.
/// </summary>
public class ConfigServiceTests
{
    private readonly ConfigService _configService = new(NullLogger<ConfigService>.Instance, TestPaths.FromCurrentDirectory());

    [Fact]
    public void DefaultYamlConfig_Deserializes_Successfully()
    {
        (List<SyncPath> syncPaths, List<string> exclusions, _) =
            _configService.LoadYamlConfig(ConfigService.DefaultYamlConfig);

        // Assert — template must produce non-empty lists
        Assert.NotNull(syncPaths);
        Assert.NotEmpty(syncPaths);
        Assert.NotNull(exclusions);
        Assert.NotEmpty(exclusions);
    }

    [Fact]
    public void DefaultYamlConfig_Contains_Expected_SyncPaths()
    {
        (List<SyncPath> syncPaths, _, _) =
            _configService.LoadYamlConfig(ConfigService.DefaultYamlConfig);

        // The default template ships with BepInEx/plugins and BepInEx/patchers enabled
        Assert.Contains(syncPaths, sp => sp.Path == "BepInEx/plugins" && sp.Enabled);
        Assert.Contains(syncPaths, sp => sp.Path == "BepInEx/patchers" && sp.Enabled);

        // Server mods keep passwords and keys in their settings, and an advertised path can be
        // downloaded by anyone even while it is off. So it is an example to uncomment.
        Assert.DoesNotContain(syncPaths, sp => sp.Path.StartsWith("SPT_Runtime", StringComparison.Ordinal));
    }

    [Fact]
    public void DefaultYamlConfig_Contains_Expected_Exclusions()
    {
        (_, List<string> exclusions, _) =
            _configService.LoadYamlConfig(ConfigService.DefaultYamlConfig);

        // SPT core must always be excluded
        Assert.Contains("BepInEx/plugins/sptushonka", exclusions);
        Assert.Contains("BepInEx/patchers/sptushonka-prepatch.dll", exclusions);

        // NarcoNet client plugin excluded (manual update by default)
        Assert.Contains("BepInEx/plugins/MadManBeavis-NarcoNet", exclusions);
    }

    [Fact]
    public void DefaultYamlConfig_SyncPath_Defaults_Match_Record_Defaults()
    {
        (List<SyncPath> syncPaths, _, _) =
            _configService.LoadYamlConfig(ConfigService.DefaultYamlConfig);

        // Simple string-format sync paths should get the record defaults
        SyncPath plugins = syncPaths.First(sp => sp.Path == "BepInEx/plugins");
        Assert.True(plugins.Enabled);
        Assert.False(plugins.Enforced);
        Assert.False(plugins.Silent);
        Assert.True(plugins.RestartRequired);
    }

    [Fact]
    public void DefaultYamlConfig_Uses_The_SPT_41_Server_Directory()
    {
        (List<SyncPath> syncPaths, List<string> exclusions, _) =
            _configService.LoadYamlConfig(ConfigService.DefaultYamlConfig);

        // SPT 4.1 renamed the server directory from 'SPT' to 'SPT_Runtime'. Nothing the template
        // ships may still be rooted at the old name — such paths silently match nothing.
        string legacyPrefix = ConfigService.LegacyServerDirName + "/";
        Assert.DoesNotContain(syncPaths, sp => sp.Path.StartsWith(legacyPrefix, StringComparison.Ordinal));
        Assert.DoesNotContain(exclusions, e => e.StartsWith(legacyPrefix, StringComparison.Ordinal));

        // ...and the server-side entries it does ship must use the new name
        Assert.Contains(exclusions, e => e.StartsWith($"{ConfigService.ServerDirName}/user/mods", StringComparison.Ordinal));
    }

    [Fact]
    public void DefaultYamlConfig_Targets_Nothing_In_The_Game_Data_Folder()
    {
        (List<SyncPath> syncPaths, _, _) =
            _configService.LoadYamlConfig(ConfigService.DefaultYamlConfig);

        // SPT 5.0's client is IL2CPP: there is no Managed folder for a mod to put assemblies in, and
        // everything else in there belongs to the game.
        Assert.DoesNotContain(syncPaths, sp =>
            sp.Path.StartsWith("EscapeFromTarkov_Data", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Spts_Own_Client_Files_Are_Excluded_Even_By_A_Config_From_Spt_4()
    {
        // The upgrade that would hurt: the old config excludes 'BepInEx/plugins/spt', which SPT 5.0
        // no longer has, and a server outside a game install has no 'sptushonka' folder. Without the
        // exclusion every client is told to delete SPT.
        string dir = Directory.CreateTempSubdirectory("narconet-spt5").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "config.yaml"), """
                syncPaths:
                  - BepInEx/plugins
                  - BepInEx/patchers
                exclusions:
                  - BepInEx/plugins/spt
                  - BepInEx/patchers/spt-prepatch.dll
                """);

            Server.Models.NarcoNetConfig config = await _configService.LoadConfigAsync(dir);

            foreach (string file in new[]
                     {
                         "BepInEx/plugins/sptushonka/SPTushonka.Core.dll",
                         "BepInEx/patchers/sptushonka-prepatch.dll",
                     })
            {
                Assert.Contains(config.Exclusions, e => Glob.CreateNoEnd(e).IsMatch(file));
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
