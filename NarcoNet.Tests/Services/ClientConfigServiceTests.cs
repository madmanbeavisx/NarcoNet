using NarcoNet.Services;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Unit tests for ClientConfigService
/// </summary>
public class ClientConfigServiceTests
{
    [Fact]
    public void The_Retired_Headless_Template_Stays_Frozen()
    {
        // It is a fingerprint for Exclusions.json files written by 1.3.0 and earlier, not a live
        // list. Change an entry and those files stop being recognised, so they keep excluding mods
        // the server's headless profile wants synced — forever, and silently.
        var service = new ClientConfigService();

        var exclusions = service.GetRetiredHeadlessTemplate();

        Assert.Equal(44, exclusions.Count);
        Assert.Equal("BepInEx/plugins/Fika/Fika.Headless*", exclusions[0]);
        Assert.Equal("BepInEx/plugins/Fika/LICENSE-HEADLESS*", exclusions[1]);
        Assert.Contains("BepInEx/plugins/AmandsSense/", exclusions);
        Assert.Contains("BepInEx/plugins/mpstark-dynamicmaps", exclusions);

        // Written with a capital P in the shipped list. Part of the fingerprint, typo and all.
        Assert.Contains("BepInEx/Plugins/NerfBotGrenades.dll", exclusions);
    }

    [Fact]
    public void ThrowsException_WhenNotInitialized()
    {
        // Arrange
        var service = new ClientConfigService();

        // Act & Assert
        Assert.Throws<InvalidOperationException>(() => service.DeleteRemovedFiles);
        Assert.Throws<InvalidOperationException>(() => service.SyncPathToggles);
        Assert.Throws<InvalidOperationException>(() => service.EnabledSyncPaths);
    }

}
