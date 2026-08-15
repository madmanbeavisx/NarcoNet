using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

using SyncPathFileList = Dictionary<string, List<string>>;
using SyncPathModFiles = Dictionary<string, Dictionary<string, ModFile>>;

/// <summary>
///     Removals are "local files the server does not have", so a sync path the server advertises as
///     completely empty asks the client to delete everything under it. That is a server
///     misconfiguration far more often than a real request, and for a path rooted in game data it
///     would brick the install — so those removals are suppressed by default.
/// </summary>
public class FullWipeGuardTests
{
    private static ModFile File(string hash = "h") => new(Hash: hash, Directory: false);

    private static SyncPathModFiles Files(string syncPath, params string[] names) =>
        new() { [syncPath] = names.ToDictionary(n => n, _ => File()) };

    [Fact]
    public void Empty_Remote_With_Local_Files_Is_Reported_As_A_Full_Wipe()
    {
        const string path = "EscapeFromTarkov_Data/Managed/Unity.VectorGraphics.dll";
        List<SyncPath> syncPaths = [new(Path: path)];

        SyncPathModFiles local = Files(path, path);
        SyncPathModFiles remote = new() { [path] = new Dictionary<string, ModFile>() };
        SyncPathFileList removed = new() { [path] = [path] };

        Dictionary<string, int> wipes = Sync.FindFullWipes(syncPaths, local, remote, removed);

        Assert.Equal(1, Assert.Contains(path, wipes));
    }

    [Fact]
    public void Partial_Cleanup_Is_Left_Alone()
    {
        // The server still has files here, so removing a few is ordinary housekeeping.
        const string path = "BepInEx/plugins";
        List<SyncPath> syncPaths = [new(Path: path)];

        SyncPathModFiles local = Files(path, "BepInEx/plugins/a.dll", "BepInEx/plugins/b.dll");
        SyncPathModFiles remote = Files(path, "BepInEx/plugins/a.dll");
        SyncPathFileList removed = new() { [path] = ["BepInEx/plugins/b.dll"] };

        Assert.Empty(Sync.FindFullWipes(syncPaths, local, remote, removed));
    }

    [Fact]
    public void Nothing_To_Remove_Is_Not_A_Wipe()
    {
        const string path = "BepInEx/plugins";
        List<SyncPath> syncPaths = [new(Path: path)];

        SyncPathModFiles local = new() { [path] = new Dictionary<string, ModFile>() };
        SyncPathModFiles remote = new() { [path] = new Dictionary<string, ModFile>() };
        SyncPathFileList removed = new() { [path] = [] };

        Assert.Empty(Sync.FindFullWipes(syncPaths, local, remote, removed));
    }

    [Fact]
    public void Client_With_No_Local_Files_Is_Not_A_Wipe()
    {
        // Nothing to lose — a first-time client should not trip the guard.
        const string path = "BepInEx/plugins";
        List<SyncPath> syncPaths = [new(Path: path)];

        SyncPathModFiles local = new() { [path] = new Dictionary<string, ModFile>() };
        SyncPathModFiles remote = new() { [path] = new Dictionary<string, ModFile>() };
        SyncPathFileList removed = new() { [path] = [] };

        Assert.Empty(Sync.FindFullWipes(syncPaths, local, remote, removed));
    }

    [Fact]
    public void Each_Sync_Path_Is_Judged_Independently()
    {
        const string good = "BepInEx/plugins";
        const string missing = "BepInEx/patchers";
        List<SyncPath> syncPaths = [new(Path: good), new(Path: missing)];

        SyncPathModFiles local = new()
        {
            [good] = new Dictionary<string, ModFile> { ["BepInEx/plugins/a.dll"] = File() },
            [missing] = new Dictionary<string, ModFile> { ["BepInEx/patchers/p.dll"] = File() },
        };
        SyncPathModFiles remote = new()
        {
            [good] = new Dictionary<string, ModFile> { ["BepInEx/plugins/a.dll"] = File() },
            [missing] = new Dictionary<string, ModFile>(),
        };
        SyncPathFileList removed = new()
        {
            [good] = [],
            [missing] = ["BepInEx/patchers/p.dll"],
        };

        Dictionary<string, int> wipes = Sync.FindFullWipes(syncPaths, local, remote, removed);

        Assert.Equal(1, Assert.Contains(missing, wipes));
        Assert.DoesNotContain(good, wipes);
    }
}
