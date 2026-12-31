using System.Diagnostics;

using NarcoNet.Utilities;

namespace NarcoNet.Tests.Unit;

public sealed class EmptiedFoldersTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-emptied-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Folder(string path) => Directory.CreateDirectory(Path.Combine(_root, path)).FullName;

    [Fact]
    public void Works_With_Either_Separator()
    {
        string mod = Folder("BepInEx/plugins/Gone/assets");

        EmptiedFolders.RemoveAbove(_root, @"BepInEx\plugins\Gone\assets\a.dll.narconet_old");

        Assert.False(Directory.Exists(Path.GetDirectoryName(mod)));
        Assert.True(Directory.Exists(Path.Combine(_root, "BepInEx/plugins")));
    }

    [Fact]
    public void Stops_At_A_Folder_With_Something_In_It()
    {
        Folder("BepInEx/plugins/Mod/empty");
        string file = Path.Combine(_root, "BepInEx/plugins/Mod/Mod.dll");
        File.WriteAllText(file, "");

        EmptiedFolders.RemoveAbove(_root, "BepInEx/plugins/Mod/empty/a.cfg");

        Assert.True(File.Exists(file));
        Assert.False(Directory.Exists(Path.Combine(_root, "BepInEx/plugins/Mod/empty")));
    }

    [Fact]
    public void Keeps_A_Link_To_A_Folder_Elsewhere()
    {
        string elsewhere = Folder("elsewhere");
        Folder("BepInEx/plugins/Mod");
        string link = Path.Combine(_root, "BepInEx", "plugins", "Mod", "assets");
        if (OperatingSystem.IsWindows())
        {
            // A junction, which needs no special rights.
            using Process made = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{elsewhere}\"")
                { CreateNoWindow = true })!;
            made.WaitForExit();
        }
        else
        {
            Directory.CreateSymbolicLink(link, elsewhere);
        }

        Assert.True(Directory.Exists(link));
        EmptiedFolders.RemoveAbove(_root, "BepInEx/plugins/Mod/assets/a.bundle");

        Assert.True(Directory.Exists(link));
        Directory.Delete(link);
    }

    [Fact]
    public void Leaves_What_Is_Outside_The_Game_Alone()
    {
        string outside = Folder("outside/a/b");
        string game = Folder("game");

        EmptiedFolders.RemoveAbove(game, "../outside/a/b/file.dll");

        Assert.True(Directory.Exists(outside));
    }
}
