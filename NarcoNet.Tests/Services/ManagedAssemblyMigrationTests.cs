using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     A config written before the template carried the Managed-assembly sync paths gets them added
///     once, so an existing server stops shipping DynamicMaps half-installed without its admin having
///     to read a changelog.
///
///     Once, and only into a config that does not already have them: re-adding entries an admin has
///     deleted would also mint a config backup on every start.
/// </summary>
public class ManagedAssemblyMigrationTests : IDisposable
{
    private const string VectorGraphics = "EscapeFromTarkov_Data/Managed/Unity.VectorGraphics.dll";
    private const string Bridge = "EscapeFromTarkov_Data/Managed/Unity.InternalAPIEngineBridge.003.dll";

    private readonly string _root = Directory.CreateTempSubdirectory("narconet-migrate").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private string ModDir => Path.Combine(_root, "SPT_Runtime", "user", "mods", "NarcoNet-Server");

    /// <summary>A config from before these entries existed.</summary>
    private const string OldConfig =
        """
        syncPaths:
          # What every client gets.
          - BepInEx/plugins
          - BepInEx/patchers

        # ── Exclusions ──
        exclusions:
          - '**/*.log'
        profiles:
        """;

    private async Task<NarcoNetConfig> LoadAsync(string yaml = OldConfig, string fileName = "config.yaml")
    {
        Directory.CreateDirectory(ModDir);
        await File.WriteAllTextAsync(Path.Combine(ModDir, fileName), yaml);

        return await LoadAgainAsync();
    }

    /// <summary>A second load is a restart: the config on disk is whatever the last one left.</summary>
    private Task<NarcoNetConfig> LoadAgainAsync() =>
        new ConfigService(NullLogger<ConfigService>.Instance, TestPaths.Stock(_root)).LoadConfigAsync(ModDir);

    private string ConfigText(string fileName = "config.yaml") =>
        File.ReadAllText(Path.Combine(ModDir, fileName));

    private int Backups => Directory.GetFiles(ModDir, "config.*.bak").Length;

    [Fact]
    public async Task An_Old_Config_Gains_The_Entries()
    {
        NarcoNetConfig config = await LoadAsync();

        Assert.Contains(config.SyncPaths, sp => sp.Path == VectorGraphics && sp.Auto);
        Assert.Contains(config.SyncPaths, sp => sp.Path == Bridge && sp.Auto);

        // On disk too, or the admin cannot see or edit them.
        Assert.Contains(VectorGraphics, ConfigText(), StringComparison.Ordinal);
        Assert.Equal(1, Backups);
    }

    [Fact]
    public async Task What_Was_Already_There_Is_Untouched()
    {
        await LoadAsync();

        string text = ConfigText();

        Assert.Contains("BepInEx/plugins", text, StringComparison.Ordinal);
        Assert.Contains("# What every client gets.", text, StringComparison.Ordinal);
        Assert.Contains("exclusions:", text, StringComparison.Ordinal);
    }

    /// <summary>The banner belongs to the section under it, so the new entries go above it.</summary>
    [Fact]
    public async Task The_Next_Section_Keeps_Its_Comment_Banner()
    {
        await LoadAsync();

        string text = ConfigText();

        Assert.True(text.IndexOf(VectorGraphics, StringComparison.Ordinal)
                    < text.IndexOf("# ── Exclusions ──", StringComparison.Ordinal),
            "the entries must land inside syncPaths, not under the exclusions banner");
    }

    [Fact]
    public async Task Restarting_Does_Not_Add_Them_Twice()
    {
        await LoadAsync();
        NarcoNetConfig config = await LoadAgainAsync();

        Assert.Single(config.SyncPaths, sp => sp.Path == VectorGraphics);
        Assert.Equal(1, Backups);
    }

    [Fact]
    public async Task Deleting_Them_Makes_Them_Stay_Deleted()
    {
        await LoadAsync();

        await File.WriteAllTextAsync(Path.Combine(ModDir, "config.yaml"), OldConfig);
        NarcoNetConfig config = await LoadAgainAsync();

        Assert.DoesNotContain(config.SyncPaths, sp => sp.Path == VectorGraphics);
        Assert.Equal(1, Backups);
    }

    [Fact]
    public async Task A_Config_That_Already_Has_Them_Is_Not_Rewritten()
    {
        string current =
            $"""
             syncPaths:
               - BepInEx/plugins
               - name: "My own entry"
                 path: {VectorGraphics}
                 enabled: true
             exclusions: []
             profiles:
             """;

        NarcoNetConfig config = await LoadAsync(current);

        Assert.Equal(0, Backups);
        Assert.Equal(current, ConfigText());

        // And the admin's own choice stands rather than being replaced by the auto one.
        SyncPath entry = Assert.Single(config.SyncPaths, sp => sp.Path == VectorGraphics);
        Assert.False(entry.Auto);
        Assert.True(entry.Enabled);
    }

    /// <summary>The comment block names these paths, so a text search would find them either way.</summary>
    [Fact]
    public async Task A_Config_Only_Mentioning_Them_In_A_Comment_Still_Gains_Them()
    {
        string commented =
            $"""
             syncPaths:
               - BepInEx/plugins
               # {VectorGraphics} goes here one day
             exclusions: []
             profiles:
             """;

        NarcoNetConfig config = await LoadAsync(commented);

        Assert.Contains(config.SyncPaths, sp => sp.Path == VectorGraphics && sp.Auto);
    }

    [Fact]
    public async Task A_Json_Config_Is_Never_Rewritten()
    {
        NarcoNetConfig config = await LoadAsync(
            """
            { "syncPaths": [ "BepInEx/plugins" ], "exclusions": [] }
            """,
            "config.json");

        Assert.DoesNotContain(config.SyncPaths, sp => sp.Path == VectorGraphics);
        Assert.Equal(0, Backups);
    }

    [Theory]
    // Zero-indented sequence items are valid YAML under a key, and a two-space block would not join
    // them — mixing indents inside one sequence does not parse.
    [InlineData("syncPaths:\n- BepInEx/plugins\nexclusions: []\nprofiles:\n")]
    [InlineData("syncPaths:\n    - BepInEx/plugins\nexclusions: []\nprofiles:\n")]
    [InlineData("syncPaths:\r\n  - BepInEx/plugins\r\nexclusions: []\r\nprofiles:\r\n")]
    public async Task Whatever_Indent_And_Line_Ending_The_File_Uses(string yaml)
    {
        NarcoNetConfig config = await LoadAsync(yaml);

        Assert.Contains(config.SyncPaths, sp => sp.Path == VectorGraphics && sp.Auto);
        Assert.Contains(config.SyncPaths, sp => sp.Path == "BepInEx/plugins");
    }

    [Fact]
    public void A_Config_With_No_SyncPaths_Sequence_Is_Left_Alone()
    {
        Assert.Null(ConfigService.AppendSyncPathEntries(
            "syncPaths: []\nexclusions: []\n", ConfigService.ManagedAssemblySyncPaths));

        Assert.Null(ConfigService.AppendSyncPathEntries(
            "exclusions: []\n", ConfigService.ManagedAssemblySyncPaths));
    }

    /// <summary>
    ///     The migration ships its own copy of the block, so this is what stops the two drifting.
    /// </summary>
    [Fact]
    public void MigratedBlock_Matches_The_Template()
    {
        var configService = new ConfigService(NullLogger<ConfigService>.Instance, TestPaths.FromCurrentDirectory());

        (List<SyncPath> fromTemplate, _, _) = configService.LoadYamlConfig(ConfigService.DefaultYamlConfig);
        (List<SyncPath> fromBlock, _, _) = configService.LoadYamlConfig(
            "syncPaths:\n" + ConfigService.ManagedAssemblySyncPaths + "\nexclusions: []\n");

        foreach (string path in ConfigService.ManagedAssemblyPaths)
        {
            Assert.Equal(
                Assert.Single(fromTemplate, sp => sp.Path == path),
                Assert.Single(fromBlock, sp => sp.Path == path));
        }
    }
}
