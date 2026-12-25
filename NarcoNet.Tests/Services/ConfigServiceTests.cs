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
        Assert.Contains("BepInEx/plugins/spt", exclusions);
        Assert.Contains("BepInEx/patchers/spt-prepatch.dll", exclusions);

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

    [Theory]
    [InlineData("EscapeFromTarkov_Data/Managed/Unity.VectorGraphics.dll")]
    [InlineData("EscapeFromTarkov_Data/Managed/Unity.InternalAPIEngineBridge.003.dll")]
    public void DefaultYamlConfig_Ships_DynamicMaps_Managed_Targets_Auto(string expectedPath)
    {
        (List<SyncPath> syncPaths, _, _) =
            _configService.LoadYamlConfig(ConfigService.DefaultYamlConfig);

        SyncPath entry = Assert.Single(syncPaths, sp => sp.Path == expectedPath);

        // The file only exists on servers whose admin put it there, so the server answers this from
        // disk rather than the admin having to remember. Before that answer it is off.
        Assert.True(entry.Auto);
        Assert.False(entry.Enabled);

        // The game loads these assemblies, so they can only be swapped in across a restart.
        Assert.True(entry.RestartRequired);

        // Never enforced by default — the admin opts in, the client keeps the ability to opt out.
        Assert.False(entry.Enforced);
    }

    [Fact]
    public void DefaultYamlConfig_Never_Targets_The_Managed_Directory_Itself()
    {
        (List<SyncPath> syncPaths, _, _) =
            _configService.LoadYamlConfig(ConfigService.DefaultYamlConfig);

        // Syncing the whole Managed folder against a server that lacks it reports "no files
        // here" to clients, which with deleteRemovedFiles wipes the game's own assemblies.
        Assert.DoesNotContain(syncPaths, sp =>
            sp.Path.TrimEnd('/').Equals("EscapeFromTarkov_Data/Managed", StringComparison.OrdinalIgnoreCase) ||
            sp.Path.TrimEnd('/').Equals("EscapeFromTarkov_Data", StringComparison.OrdinalIgnoreCase));
    }
}
