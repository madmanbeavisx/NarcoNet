using BepInEx.Logging;

namespace NarcoNet.Tests.Services;

public sealed class LeftoverFilesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-leftover-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string file)
    {
        string path = Path.Combine(_root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    private void Sweep() => LeftoverFiles.Sweep(_root, ["BepInEx/plugins", "BepInEx/patchers"], new ManualLogSource("test"));

    [Fact]
    public void Takes_Both_Kinds_And_Nothing_Else()
    {
        string old = Write("BepInEx/plugins/Mod/Mod.dll.narconet_old");
        string part = Write("BepInEx/plugins/Mod/a.bundle.narconet_part");
        string kept = Write("BepInEx/plugins/Mod/Mod.dll");

        Sweep();

        Assert.False(File.Exists(old));
        Assert.False(File.Exists(part));
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public void Takes_The_Folder_Of_A_Removed_Plugin_That_Was_In_Use()
    {
        Write("BepInEx/patchers/ServerSettings/ServerSettings.Patcher.dll.narconet_old");
        Write("BepInEx/patchers/Other/files/a.dll.narconet_old");
        Write("BepInEx/patchers/Other/files/b.dll.narconet_old");

        Sweep();

        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(_root, "BepInEx/patchers")));
    }
}
