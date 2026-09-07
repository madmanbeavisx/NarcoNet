using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     What the server advertises for a file it cannot read.
///
///     A mod may hold its own files open — Raid Review keeps a SQLite database open for as long as
///     SPT runs. Such a file is listed with an empty hash, which clients leave alone, and every
///     other file in the listing is served as usual.
/// </summary>
public class UnreadableFileListingTests : IDisposable
{
    private const string Plugins = "BepInEx/plugins";

    private readonly string _root = Directory.CreateTempSubdirectory("narconet-unreadable").FullName;
    private readonly SyncService _sync;

    public UnreadableFileListingTests()
    {
        _sync = new SyncService(NullLogger<SyncService>.Instance, TestPaths.Stock(_root));

        Write($"{Plugins}/SomeMod/SomeMod.dll", "mod");
        Write($"{Plugins}/SomeMod/live.db", "database");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private void Write(string relative, string content)
    {
        string full = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private string Disk(string relative) =>
        Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private async Task<Dictionary<string, ModFile>> ServedAsync()
    {
        List<SyncPath> syncPaths = [new SyncPath(Path: Plugins, Name: "Plugins", Enabled: true)];

        ResolvedProfile profile = ProfileResolver.Resolve(
            "default", syncPaths, [], new Dictionary<string, ProfileOverride>(ProfileResolver.NameComparer));

        Dictionary<string, Dictionary<string, ModFile>> hashes =
            await _sync.HashModFilesAsync(profile.SyncPaths, profile);

        return hashes[Plugins];
    }

    [Fact]
    public async Task A_File_Held_Open_Is_Listed_Without_A_Hash()
    {
        using FileStream _ = new(Disk($"{Plugins}/SomeMod/live.db"),
            FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Dictionary<string, ModFile> served = await ServedAsync();

        Assert.Equal(string.Empty, served[$"{Plugins}/SomeMod/live.db"].Hash);
    }

    [Fact]
    public async Task The_Rest_Of_The_Listing_Is_Still_Served()
    {
        using FileStream _ = new(Disk($"{Plugins}/SomeMod/live.db"),
            FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Dictionary<string, ModFile> served = await ServedAsync();

        Assert.NotEmpty(served[$"{Plugins}/SomeMod/SomeMod.dll"].Hash);
    }

    [Fact]
    public async Task A_File_Its_Mod_Holds_Open_For_Writing_Still_Hashes()
    {
        // The share mode a mod's own writer uses: readable, and hashed like anything else.
        using FileStream _ = new(Disk($"{Plugins}/SomeMod/live.db"),
            FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        Dictionary<string, ModFile> served = await ServedAsync();

        Assert.NotEmpty(served[$"{Plugins}/SomeMod/live.db"].Hash);
    }
}
