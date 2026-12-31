using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     NarcoNet writes its diagnostic dump and its config backups into its own mod folder, which is
///     inside 'SPT_Runtime/user/mods'. The dump is stamped with a generation time, so it changes on
///     every hash computation: a server syncing its mods used to push it to every client, forever,
///     in a path that can ask them to restart.
///
///     The exclusion is derived from the mod folder rather than shipped in the template, because the
///     folder name is whatever the admin installed the mod as, and a template line would never reach
///     a config that already exists.
/// </summary>
public class ConfigServiceOwnFilesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-own-files").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private async Task<List<string>> LoadAsync(string yaml, string serverDir = "SPT_Runtime", string modName = "NarcoNet-Server")
    {
        string modDir = Path.Combine(_root, serverDir, "user", "mods", modName);
        Directory.CreateDirectory(modDir);
        await File.WriteAllTextAsync(Path.Combine(modDir, "config.yaml"), yaml);

        ServerPathService paths = serverDir == "SPT_Runtime" ? TestPaths.Stock(_root) : TestPaths.Aliased(_root, serverDir);
        NarcoNetConfig config = await new ConfigService(NullLogger<ConfigService>.Instance, paths).LoadConfigAsync(modDir);

        // These tests assert the exact list, and are about what the mod folder contributes. The
        // transient markers are added everywhere and unconditionally — TransientArtifactExclusionTests
        // owns those.
        return
        [
            .. config.Exclusions.Where(e =>
                !e.Contains(NarcoNetConstants.OldExtension, StringComparison.Ordinal)
                && !e.Contains(NarcoNetConstants.PartExtension, StringComparison.Ordinal)),
        ];
    }

    private const string ServerModsSynced = """
                                            syncPaths:
                                              - SPT_Runtime/user/mods
                                            exclusions: []
                                            """;

    private static bool Excludes(List<string> exclusions, string path) =>
        exclusions.Any(e => Glob.CreateNoEnd(e).IsMatch(path));

    [Fact]
    public async Task The_Hash_Dump_Is_Excluded_When_The_Server_Mods_Are_Synced()
    {
        List<string> exclusions = await LoadAsync(ServerModsSynced);

        Assert.True(Excludes(exclusions, "SPT_Runtime/user/mods/NarcoNet-Server/data/NarcoNet_KnownFiles.txt"));

        // One dump per profile, so the exclusion must cover the whole data folder rather than a name.
        Assert.True(Excludes(exclusions, "SPT_Runtime/user/mods/NarcoNet-Server/data/NarcoNet_KnownFiles_headless.txt"));
    }

    /// <summary>
    ///     Excluded as well as withheld, because a client treats a file the server does not list as
    ///     deleted. On a machine that is both, that would delete the host's own settings.
    /// </summary>
    [Theory]
    [InlineData("syncPaths:\n  - SPT_Runtime/user/mods\nexclusions: []\n")]
    [InlineData("syncPaths:\n  - path: SPT_Runtime/user/mods\n    enabled: false\nexclusions: []\n")]
    [InlineData("syncPaths:\n  - BepInEx/plugins\nexclusions: []\n"
                + "profiles:\n  mirror:\n    syncPaths:\n      add:\n        - SPT_Runtime/user/mods\n")]
    public async Task Fikas_Settings_Are_Excluded_When_The_Server_Mods_Are_Synced(string yaml)
    {
        List<string> exclusions = await LoadAsync(yaml);

        Assert.True(Excludes(exclusions, "SPT_Runtime/user/mods/fika-server/assets/configs/fika.jsonc"));
        Assert.False(Excludes(exclusions, "SPT_Runtime/user/mods/fika-server/FikaServer.dll"));
    }

    [Fact]
    public async Task Config_Backups_Are_Excluded()
    {
        List<string> exclusions = await LoadAsync(ServerModsSynced);

        Assert.True(Excludes(exclusions, "SPT_Runtime/user/mods/NarcoNet-Server/config.yaml.20260821-120000.bak"));
    }

    [Fact]
    public async Task The_Config_Is_Excluded_And_The_Mod_Itself_Is_Not()
    {
        // The config names the admins and their mods. An admin mirroring a second server still gets
        // the mod's own files, and a machine that is both does not lose its config.
        List<string> exclusions = await LoadAsync(ServerModsSynced);

        foreach (string name in new[] { "config.yaml", "config.yml", "config.json", "config.jsonc", "settings.yaml" })
        {
            Assert.True(Excludes(exclusions, "SPT_Runtime/user/mods/NarcoNet-Server/" + name));
        }

        Assert.False(Excludes(exclusions, "SPT_Runtime/user/mods/NarcoNet-Server/NarcoNet.Server.dll"));
    }

    [Fact]
    public async Task A_Renamed_Mod_Folder_Is_Still_Covered()
    {
        List<string> exclusions = await LoadAsync(ServerModsSynced, modName: "zzz-NarcoNet");

        Assert.True(Excludes(exclusions, "SPT_Runtime/user/mods/zzz-NarcoNet/data/NarcoNet_KnownFiles.txt"));
    }

    [Fact]
    public async Task The_Exclusion_Is_Written_The_Way_Clients_Are_Served()
    {
        // Docker installs to /opt/spt, so the folder on disk is 'spt'. Exclusions are canonical.
        List<string> exclusions = await LoadAsync(ServerModsSynced, serverDir: "spt");

        Assert.Contains("SPT_Runtime/user/mods/NarcoNet-Server/data", exclusions);
        Assert.DoesNotContain(exclusions, e => e.StartsWith("spt/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Nothing_Is_Added_When_No_Sync_Path_Reaches_The_Mod_Folder()
    {
        List<string> exclusions = await LoadAsync("""
                                                  syncPaths:
                                                    - BepInEx/plugins
                                                  exclusions: []
                                                  """);

        Assert.DoesNotContain(exclusions, e => e.Contains("NarcoNet-Server", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_Disabled_Sync_Path_Covering_It_Is_Enough()
    {
        // A disabled path used to be dropped before any client saw it, so nothing it covered could
        // ever be pushed. It is advertised now so a player can switch it on, and the dump changes on
        // every hash computation — one player ticking this would re-download it forever.
        List<string> exclusions = await LoadAsync("""
                                                  syncPaths:
                                                    - path: SPT_Runtime/user/mods
                                                      enabled: false
                                                  exclusions: []
                                                  """);

        Assert.Contains(exclusions, e => e.Contains("NarcoNet-Server", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_Admin_Who_Already_Excluded_The_Whole_Mod_Folder_Gets_No_Extra_Entries()
    {
        List<string> exclusions = await LoadAsync("""
                                                  syncPaths:
                                                    - SPT_Runtime/user/mods
                                                  exclusions:
                                                    - SPT_Runtime/user/mods/NarcoNet-Server
                                                  """);

        Assert.Equal(["SPT_Runtime/user/mods/NarcoNet-Server", NarcoNetConstants.FikaServerSettings], exclusions);
    }

    [Fact]
    public async Task The_Entry_The_Template_Ships_Is_Not_Duplicated()
    {
        // The template documents the same exclusion on the sync path; both must not appear.
        List<string> exclusions = await LoadAsync("""
                                                  syncPaths:
                                                    - path: SPT_Runtime/user/mods
                                                      exclusions:
                                                        - NarcoNet-Server/data
                                                        - NarcoNet-Server/config.*.bak
                                                  exclusions: []
                                                  """);

        // The sample joins them: also generated, also in the mod folder, also nothing a client wants.
        // So does the config, under any name it may have.
        Assert.Equal(
            [
                "SPT_Runtime/user/mods/NarcoNet-Server/data",
                "SPT_Runtime/user/mods/NarcoNet-Server/config.*.bak",
                "SPT_Runtime/user/mods/NarcoNet-Server/config.yaml.sample",
                "SPT_Runtime/user/mods/NarcoNet-Server/settings.yaml.sample",
                "SPT_Runtime/user/mods/NarcoNet-Server/config.yaml",
                "SPT_Runtime/user/mods/NarcoNet-Server/config.yml",
                "SPT_Runtime/user/mods/NarcoNet-Server/config.jsonc",
                "SPT_Runtime/user/mods/NarcoNet-Server/config.json",
                "SPT_Runtime/user/mods/NarcoNet-Server/settings.yaml",
                NarcoNetConstants.FikaServerSettings,
            ],
            exclusions);
    }

    /// <summary>
    ///     NarcoNet_Data is where each client keeps its own state: what NarcoNet installed there,
    ///     updates staged for the next restart, the player's exclusion list. The server holds none
    ///     of it, so a sync path covering the folder turns every one of those files into a local
    ///     file the server does not have — which is a removal.
    /// </summary>
    [Fact]
    public async Task ASyncPathCoveringTheClientDataFolder_ExcludesIt()
    {
        List<string> exclusions = await LoadAsync("""
                                                  syncPaths:
                                                    - NarcoNet_Data
                                                  exclusions: []
                                                  """);

        Assert.Contains(exclusions, e => e.StartsWith("NarcoNet_Data", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NoSyncPathCoveringIt_AddsNothing()
    {
        List<string> exclusions = await LoadAsync("""
                                                  syncPaths:
                                                    - BepInEx/plugins
                                                  exclusions: []
                                                  """);

        Assert.DoesNotContain(exclusions, e => e.StartsWith("NarcoNet_Data", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnAdminWhoAlreadyExcludedIt_GetsNoDuplicate()
    {
        List<string> exclusions = await LoadAsync("""
                                                  syncPaths:
                                                    - NarcoNet_Data
                                                  exclusions:
                                                    - NarcoNet_Data/
                                                  """);

        Assert.Single(exclusions, e => e.StartsWith("NarcoNet_Data", StringComparison.Ordinal));
    }

    /// <summary>
    ///     BepInEx/config is somewhere an admin may legitimately sync — it holds every mod's
    ///     settings. NarcoNet's own file sits among them and must not go: it stores the player's
    ///     sync-path choices, so replacing it installs mods they declined, and deleting it (the
    ///     server has no copy) resets every choice at once.
    /// </summary>
    [Fact]
    public async Task ASyncPathCoveringModSettings_ExcludesOurOwn()
    {
        List<string> exclusions = await LoadAsync("""
                                                  syncPaths:
                                                    - BepInEx/config
                                                  exclusions: []
                                                  """);

        Assert.True(Excludes(exclusions, "BepInEx/config/com.madmanbeavis.narconet.cfg"));

        // Releases up to 1.2.1 used a suffixed GUID and those files are still on disk.
        Assert.True(Excludes(exclusions, "BepInEx/config/com.madmanbeavis.narconet.client.cfg"));
    }

    [Fact]
    public async Task OtherModSettingsAreStillSynced()
    {
        // The point of allowing it at all: everything that is not ours still goes.
        List<string> exclusions = await LoadAsync("""
                                                  syncPaths:
                                                    - BepInEx/config
                                                  exclusions: []
                                                  """);

        Assert.False(Excludes(exclusions, "BepInEx/config/SAIN.cfg"));
    }

    [Fact]
    public async Task NoSyncPathCoveringModSettings_AddsNothing()
    {
        List<string> exclusions = await LoadAsync("""
                                                  syncPaths:
                                                    - BepInEx/plugins
                                                  exclusions: []
                                                  """);

        Assert.DoesNotContain(exclusions, e => e.Contains("madmanbeavis", StringComparison.Ordinal));
    }
}
