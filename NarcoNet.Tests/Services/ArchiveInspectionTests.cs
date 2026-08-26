using NarcoNet.Server.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     An uploaded archive is a stranger's file. These are the reasons one is refused before anything
///     it contains is written anywhere, each named so an admin whose mod is rejected knows which
///     entry to look at.
/// </summary>
public class ArchiveInspectionTests
{
    private const string ModFolder = "SPT_Runtime/user/mods/NarcoNet-Server";

    private static ArchiveEntry File(string path, long size = 1024, long packed = 512) =>
        new(path, size, packed, IsDirectory: false, IsSymlink: false);

    private static string? Inspect(out ArchivePlan? plan, params ArchiveEntry[] entries) =>
        ArchiveInspection.Inspect(entries, ModFolder, _ => false, out plan);

    private static string? Refuse(params ArchiveEntry[] entries) => Inspect(out _, entries);

    private static ArchivePlan Accept(params ArchiveEntry[] entries)
    {
        string? refusal = Inspect(out ArchivePlan? plan, entries);

        Assert.Null(refusal);
        Assert.NotNull(plan);

        return plan;
    }

    [Fact]
    public void An_Ordinary_Client_Mod_Is_Accepted()
    {
        ArchivePlan plan = Accept(
            File("BepInEx/plugins/SomeMod/SomeMod.dll"),
            File("BepInEx/plugins/SomeMod/config.json"));

        Assert.Equal(2, plan.Files.Count);
        Assert.Equal(["BepInEx/plugins"], plan.Roots);

        // The server never loads client plugins, so nothing has to restart for them.
        Assert.False(plan.RestartRequired);
    }

    [Fact]
    public void A_Server_Mod_Says_A_Restart_Is_Needed()
    {
        // SPT has already loaded and mapped the mods it is running.
        ArchivePlan plan = Accept(File("SPT_Runtime/user/mods/SomeMod/src/mod.js"));

        Assert.True(plan.RestartRequired);
    }

    [Fact]
    public void A_Mixed_Mod_Reports_Every_Root_It_Touches()
    {
        ArchivePlan plan = Accept(
            File("BepInEx/plugins/Mixed/Mixed.dll"),
            File("SPT_Runtime/user/mods/Mixed/Mixed.dll"),
            File("EscapeFromTarkov_Data/Managed/Some.dll"));

        Assert.Equal(3, plan.Roots.Count);
        Assert.True(plan.RestartRequired);
    }

    [Fact]
    public void Whether_A_File_Is_Replaced_Is_Reported()
    {
        string? refusal = ArchiveInspection.Inspect(
            [File("BepInEx/plugins/A.dll"), File("BepInEx/plugins/B.dll")],
            ModFolder,
            path => path.EndsWith("A.dll", StringComparison.Ordinal),
            out ArchivePlan? plan);

        Assert.Null(refusal);
        Assert.True(plan!.Files.Single(f => f.Path.EndsWith("A.dll", StringComparison.Ordinal)).Replaces);
        Assert.False(plan.Files.Single(f => f.Path.EndsWith("B.dll", StringComparison.Ordinal)).Replaces);
    }

    [Theory]
    [InlineData("../../../etc/passwd")]
    [InlineData("BepInEx/plugins/../../../etc/passwd")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/Windows/System32/evil.dll")]
    [InlineData(@"C:\Windows\System32\evil.dll")]
    [InlineData(@"..\..\evil.dll")]
    public void A_Path_That_Climbs_Out_Is_Refused(string path)
    {
        Assert.NotNull(Refuse(File(path)));
    }

    [Fact]
    public void A_Symbolic_Link_Is_Refused()
    {
        // A link can point at anything on the server, and following one later would write there.
        string? refusal = Refuse(
            new ArchiveEntry("BepInEx/plugins/link.dll", 0, 0, IsDirectory: false, IsSymlink: true));

        Assert.Contains("symbolic link", refusal!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("readme.txt")]
    [InlineData("BepInEx/core/BepInEx.dll")]
    [InlineData("EscapeFromTarkov.exe")]
    [InlineData("SPT_Runtime/SPT.Server.exe")]
    [InlineData("user/launcher/config.json")]
    public void Anything_Outside_The_Allowed_Roots_Is_Refused(string path)
    {
        Assert.NotNull(Refuse(File(path)));
    }

    [Theory]
    [InlineData("SPT_Runtime/user/mods/NarcoNet-Server/config.yaml")]
    [InlineData("SPT_Runtime/user/mods/NarcoNet-Server/data/upload-key.txt")]
    [InlineData("SPT_Runtime/user/mods/NarcoNet-Server/NarcoNet.Server.dll")]
    public void An_Archive_Cannot_Overwrite_NarcoNet_Itself(string path)
    {
        // Including the key that authorised the upload.
        string? refusal = Refuse(File(path));

        Assert.Contains("NarcoNet's own folder", refusal!, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_Entries_Differing_Only_In_Case_Are_Refused()
    {
        // No client can hold both, so the archive has to say which it means.
        string? refusal = Refuse(
            File("BepInEx/plugins/SAIN/config.json"),
            File("BepInEx/plugins/sain/config.json"));

        Assert.Contains("differ only in case", refusal!, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Same_Entry_Twice_Is_Refused()
    {
        string? refusal = Refuse(File("BepInEx/plugins/A.dll"), File("BepInEx/plugins/A.dll"));

        Assert.Contains("twice", refusal!, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Zip_Bomb_Is_Refused_On_Its_Ratio()
    {
        string? refusal = Refuse(File("BepInEx/plugins/bomb.dat", size: 4L * 1024 * 1024 * 1024, packed: 4096));

        Assert.Contains("packed size", refusal!, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Large_But_Honest_Bundle_Is_Accepted()
    {
        // The ratio check must not catch a real 2 GB asset bundle that barely compresses.
        Accept(File("BepInEx/plugins/Big/assets.bundle", size: 2L * 1024 * 1024 * 1024, packed: 1_900_000_000));
    }

    [Fact]
    public void A_Small_File_Compressing_Absurdly_Well_Is_Not_A_Bomb()
    {
        // Below the floor the ratio means nothing — a kilobyte of zeroes packs to nothing.
        Accept(File("BepInEx/plugins/Small/empty.json", size: 4096, packed: 8));
    }

    [Fact]
    public void An_Archive_Unpacking_Past_The_Total_Cap_Is_Refused()
    {
        ArchiveEntry[] huge =
        [
            .. Enumerable.Range(0, 20).Select(i =>
                File($"BepInEx/plugins/Big/part{i}.bundle", size: 1024L * 1024 * 1024, packed: 900L * 1024 * 1024)),
        ];

        Assert.NotNull(Inspect(out _, huge));
    }

    [Fact]
    public void An_Archive_With_Too_Many_Entries_Is_Refused()
    {
        ArchiveEntry[] many =
        [
            .. Enumerable.Range(0, ArchiveInspection.MaxEntries + 1)
                .Select(i => File($"BepInEx/plugins/Many/{i}.txt", 16, 8)),
        ];

        Assert.NotNull(Inspect(out _, many));
    }

    [Fact]
    public void An_Empty_Archive_Is_Refused()
    {
        Assert.NotNull(Inspect(out _));
    }

    [Fact]
    public void An_Archive_Of_Only_Folders_Is_Refused()
    {
        // Nothing to install, and applying it would report success having done nothing.
        string? refusal = Refuse(
            new ArchiveEntry("BepInEx/plugins/Empty/", 0, 0, IsDirectory: true, IsSymlink: false));

        Assert.Contains("only folders", refusal!, StringComparison.Ordinal);
    }

    [Fact]
    public void Folder_Entries_Alongside_Files_Are_Skipped_Not_Refused()
    {
        ArchivePlan plan = Accept(
            new ArchiveEntry("BepInEx/plugins/Mod/", 0, 0, IsDirectory: true, IsSymlink: false),
            File("BepInEx/plugins/Mod/Mod.dll"));

        Assert.Single(plan.Files);
    }

    [Theory]
    [InlineData(@"BepInEx\plugins\Mod\Mod.dll", "BepInEx/plugins/Mod/Mod.dll")]
    [InlineData("./BepInEx/plugins/Mod/Mod.dll", "BepInEx/plugins/Mod/Mod.dll")]
    [InlineData("BepInEx//plugins///Mod/Mod.dll", "BepInEx/plugins/Mod/Mod.dll")]
    public void A_Path_Is_Normalised_The_Way_It_Will_Be_Used(string raw, string expected)
    {
        // Zips written on Windows carry backslashes, and the separator decides everything downstream.
        Assert.True(ArchiveInspection.TryNormalize(raw, out string normalized));
        Assert.Equal(expected, normalized);
    }

    [Fact]
    public void A_Root_Spelled_Differently_Is_Refused_Where_The_Filesystem_Cares()
    {
        // The file is written at the path the archive gives. Where 'bepinex' is not 'BepInEx', it
        // lands in a second folder beside the real one that BepInEx never reads — so the upload
        // succeeds and the mod is simply absent.
        using var filesystem = new CaseSensitive(true);

        string? refusal = Refuse(File("bepinex/plugins/Mod/mod.dll"));

        Assert.NotNull(refusal);
        Assert.Contains("BepInEx/plugins", refusal, StringComparison.Ordinal);
        Assert.Contains("exactly", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Same_Archive_Is_Accepted_Where_The_Filesystem_Does_Not_Care()
    {
        // On Windows it lands where it should, so refusing it would turn away an upload that works.
        using var filesystem = new CaseSensitive(false);

        Assert.Null(Refuse(File("bepinex/plugins/Mod/mod.dll")));
    }

    [Fact]
    public void The_Games_Own_Spelling_Is_Accepted_Either_Way()
    {
        foreach (bool sensitive in new[] { true, false })
        {
            using var filesystem = new CaseSensitive(sensitive);

            Assert.Null(Refuse(File("BepInEx/plugins/Mod/mod.dll")));
        }
    }

    /// <summary>Pins the filesystem for one test, whichever this machine happens to have.</summary>
    private sealed class CaseSensitive : IDisposable
    {
        private readonly bool _restore = ArchiveInspection.CaseSensitivePaths;

        public CaseSensitive(bool sensitive) => ArchiveInspection.CaseSensitivePaths = sensitive;

        public void Dispose() => ArchiveInspection.CaseSensitivePaths = _restore;
    }
}
