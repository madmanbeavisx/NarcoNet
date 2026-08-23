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

        Assert.NotNull(config.SelfUpdatePath);
        Assert.Equal(PluginDir, config.SelfUpdatePath!.Path);
    }

    /// <summary>
    ///     Enforced so the client cannot opt out of the one thing that gets it current again, and
    ///     restart-required because a loaded plugin DLL is replaced on the way back up.
    /// </summary>
    [Fact]
    public async Task TheOfferIsEnforcedAndNeedsARestart()
    {
        HostThePlugin();

        SyncPath offer = (await LoadAsync(PluginsSynced)).SelfUpdatePath!;

        Assert.True(offer.Enforced);
        Assert.True(offer.RestartRequired);
        Assert.True(offer.Silent);
    }

    [Fact]
    public async Task AServerWithNoCopyOfThePlugin_OffersNothing()
    {
        // Nothing hosted: gating here would tell the client to sync a folder that does not exist.
        NarcoNetConfig config = await LoadAsync(PluginsSynced);

        Assert.Null(config.SelfUpdatePath);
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

        Assert.Null(config.SelfUpdatePath);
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

        Assert.NotNull(config.SelfUpdatePath);
    }
}
