using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Retirement: an admin deletes a mod, and every client that already has it must lose it too.
///
///     The server has no other moment to say so. A client only ever hears about the paths the server
///     currently lists, and a deleted path is not one of them — so it has to be listed once more,
///     empty, on purpose.
/// </summary>
public class ServedPathsTests
{
    private static readonly DateTime Now = new(2026, 8, 23, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>A path this server has had files behind, which is what makes it retirable.</summary>
    private static ServedPath Served(string path, TimeSpan ago = default) =>
        new(path, path, Now - ago, Now - ago);

    /// <summary>Configured and recorded, but never with anything behind it.</summary>
    private static ServedPath NeverServed(string path) => new(path, path, Now);

    private static (List<SyncPath> Tombstones, List<ServedPath> Record) Resolve(
        List<ServedPath> previous, List<SyncPath> configured, params string[] onDisk)
    {
        var present = new HashSet<string>(onDisk, StringComparer.OrdinalIgnoreCase);

        return ServedPaths.Resolve(previous, configured, present.Contains, Now);
    }

    [Fact]
    public void APathDroppedFromTheConfigAndFromDisk_IsRetired()
    {
        (List<SyncPath> tombstones, _) = Resolve([Served("BepInEx/plugins/Gone")], []);

        SyncPath tombstone = Assert.Single(tombstones);
        Assert.Equal("BepInEx/plugins/Gone", tombstone.Path);
        Assert.True(tombstone.Retired);
    }

    /// <summary>
    ///     The signal has to be explicit. An empty listing is also what a misconfigured server looks
    ///     like, and the client refuses that one rather than deleting everything under the path.
    /// </summary>
    [Fact]
    public void ARetiredPathIsNotAChoiceAndSaysWhatItIs()
    {
        (List<SyncPath> tombstones, _) = Resolve([Served("BepInEx/plugins/Gone")], []);

        Assert.True(tombstones[0].Retired);
        Assert.False(tombstones[0].IsChoice);
    }

    /// <summary>
    ///     An opt-in entry for a mod this server does not have, since deleted from the config. No
    ///     client was ever sent anything under it, so retiring it is an instruction about nothing —
    ///     and one every client would be given for the whole retention window.
    /// </summary>
    [Fact]
    public void APathThatNeverHadFiles_IsNotRetired()
    {
        (List<SyncPath> tombstones, List<ServedPath> record) =
            Resolve([NeverServed("EscapeFromTarkov_Data/Managed/Unity.VectorGraphics.dll")], []);

        Assert.Empty(tombstones);
        Assert.Empty(record);
    }

    [Fact]
    public void APathStillInTheConfig_IsNotRetired()
    {
        (List<SyncPath> tombstones, _) = Resolve(
            [Served("BepInEx/plugins")], [new SyncPath(Path: "BepInEx/plugins")]);

        Assert.Empty(tombstones);
    }

    /// <summary>
    ///     Dropped from the config but still on disk means a catch-all above it is serving those
    ///     files now. Telling clients to delete them would fight whatever is serving them.
    /// </summary>
    [Fact]
    public void APathStillOnDisk_IsNotRetired()
    {
        (List<SyncPath> tombstones, _) = Resolve(
            [Served("BepInEx/plugins/StillThere")], [], "BepInEx/plugins/StillThere");

        Assert.Empty(tombstones);
    }

    [Fact]
    public void APathNobodyEverServed_IsNotRetired()
    {
        (List<SyncPath> tombstones, _) = Resolve([], []);

        Assert.Empty(tombstones);
    }

    [Fact]
    public void ARetiredPathStopsBeingAdvertisedAfterTheRetentionPeriod()
    {
        (List<SyncPath> tombstones, List<ServedPath> record) = Resolve(
            [Served("BepInEx/plugins/LongGone", ServedPaths.RetentionPeriod + TimeSpan.FromDays(1))], []);

        Assert.Empty(tombstones);
        Assert.Empty(record);
    }

    /// <summary>
    ///     The window counts from when the path was last actually served. Restarting the server must
    ///     not keep a retired path alive forever by refreshing its timestamp every boot.
    /// </summary>
    [Fact]
    public void ARetiredPathKeepsItsOriginalTimestamp()
    {
        ServedPath old = Served("BepInEx/plugins/Gone", TimeSpan.FromDays(10));

        (_, List<ServedPath> record) = Resolve([old], []);

        Assert.Equal(old.LastSeenUtc, Assert.Single(record).LastSeenUtc);
    }

    [Fact]
    public void ConfiguredPathsAreRecordedAfresh()
    {
        (_, List<ServedPath> record) = Resolve(
            [Served("BepInEx/plugins", TimeSpan.FromDays(10))],
            [new SyncPath(Path: "BepInEx/plugins")]);

        Assert.Equal(Now, Assert.Single(record).LastSeenUtc);
    }

    [Fact]
    public void SeparatorsDoNotDecideWhetherAPathIsRetired()
    {
        (List<SyncPath> tombstones, _) = Resolve(
            [new ServedPath(@"BepInEx\plugins", "Plugins", Now)],
            [new SyncPath(Path: "BepInEx/plugins")]);

        Assert.Empty(tombstones);
    }
}
