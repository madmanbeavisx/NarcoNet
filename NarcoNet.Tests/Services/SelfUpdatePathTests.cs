using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     A client too old for the configuration is served NarcoNet's own plugin folder and nothing
///     else, so its one available move is to update itself and restart.
///
///     That only works if the server can actually hand the plugin over. Where it cannot — no copy on
///     disk, or an exclusion covering it — gating would leave the client unable to sync and unable to
///     fix that, forever. So the offer has to be resolved at load time, and its absence has to mean
///     "do not gate" rather than "gate with nothing".
/// </summary>
public class SelfUpdatePathTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-selfupdate").FullName;

    private const string PluginDir = "BepInEx/plugins/MadManBeavis-NarcoNet";

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private void HostThePlugin()
    {
        string dir = Path.Combine(_root, "BepInEx", "plugins", "MadManBeavis-NarcoNet");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "NarcoNet.dll"), "plugin");
    }

    private void HostThePatcher()
    {
        string file = Path.Combine(_root, NarcoNetConstants.PatcherFile);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "patcher");
    }

    private async Task<NarcoNetConfig> LoadAsync(string yaml)
    {
        string modDir = Path.Combine(_root, "SPT_Runtime", "user", "mods", "NarcoNet-Server");
        Directory.CreateDirectory(modDir);
        await File.WriteAllTextAsync(Path.Combine(modDir, "config.yaml"), yaml);

        return await new ConfigService(NullLogger<ConfigService>.Instance, TestPaths.Stock(_root))
            .LoadConfigAsync(modDir);
    }

    private const string PluginsSynced = """
                                         syncPaths:
                                           - BepInEx/plugins
                                         exclusions: []
                                         """;

    [Fact]
    public async Task AServerHostingThePlugin_CanOfferSelfUpdate()
    {
        HostThePlugin();

        NarcoNetConfig config = await LoadAsync(PluginsSynced);

        Assert.Equal(PluginDir, Assert.Single(config.SelfUpdatePaths).Path);
    }

    [Fact]
    public async Task A_Server_With_Both_Offers_Both()
    {
        HostThePlugin();
        HostThePatcher();

        NarcoNetConfig config = await LoadAsync(PluginsSynced);

        Assert.Equal(NarcoNetConstants.OwnClientFolders, config.SelfUpdatePaths.Select(path => path.Path));
    }

    [Fact]
    public async Task A_Patcher_Alone_Is_Never_Offered()
    {
        HostThePatcher();

        Assert.Empty((await LoadAsync(PluginsSynced)).SelfUpdatePaths);
    }

    /// <summary>
    ///     Enforced so the client cannot opt out of the one thing that gets it current again, and
    ///     restart-required because a loaded plugin DLL is replaced on the way back up.
    /// </summary>
    [Fact]
    public async Task TheOfferIsEnforcedAndNeedsARestart()
    {
        HostThePlugin();

        HostThePatcher();

        Assert.All((await LoadAsync(PluginsSynced)).SelfUpdatePaths,
            offer => Assert.True(offer is { Enforced: true, RestartRequired: true, Silent: true }));
    }

    [Fact]
    public async Task AServerWithNoCopyOfThePlugin_OffersNothing()
    {
        // Nothing hosted: gating here would tell the client to sync a folder that does not exist.
        NarcoNetConfig config = await LoadAsync(PluginsSynced);

        Assert.Empty(config.SelfUpdatePaths);
    }

    [Fact]
    public async Task AnExcludedPluginFolder_OffersNothing()
    {
        // The walk would return an empty folder, which downstream reads as "delete your NarcoNet".
        HostThePlugin();

        NarcoNetConfig config = await LoadAsync($"""
                                                 syncPaths:
                                                   - BepInEx/plugins
                                                 exclusions:
                                                   - {PluginDir}
                                                 """);

        Assert.Empty(config.SelfUpdatePaths);
    }

    [Fact]
    public async Task TheOfferDoesNotDependOnTheAdminSyncingPlugins()
    {
        // The offer is NarcoNet's own, not something the admin opted into: a server that syncs only
        // configs must still be able to bring an out-of-date client up to date.
        HostThePlugin();

        NarcoNetConfig config = await LoadAsync("""
                                                syncPaths:
                                                  - BepInEx/config
                                                exclusions: []
                                                """);

        Assert.NotEmpty(config.SelfUpdatePaths);
    }
}
