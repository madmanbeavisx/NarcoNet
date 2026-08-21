using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     What the server advertises for a directory it excludes.
///
///     An empty directory is listed as an entry of its own, so clients do not read its absence as a
///     removal. A directory that is only empty because everything in it is excluded used to be
///     listed the same way, and the client then created the folder its admin had excluded — every
///     time, so deleting it locally never stuck. Only the spelling without a trailing slash escaped
///     it, because that one matches the directory itself as well as its contents.
/// </summary>
public class ExcludedDirectoryListingTests : IDisposable
{
    private const string Plugins = "BepInEx/plugins";
    private const string Mod = "BepInEx/plugins/acidphantasm-simpleworkoutqte";

    private readonly string _root = Directory.CreateTempSubdirectory("narconet-excluded-dir").FullName;
    private readonly SyncService _sync;

    public ExcludedDirectoryListingTests()
    {
        _sync = new SyncService(NullLogger<SyncService>.Instance, TestPaths.Stock(_root));

        Write($"{Mod}/LICENSE", "MIT");
        Write($"{Mod}/SimpleWorkoutQTE.dll", "mod");
        Write($"{Mod}/nested/data.json", "{}");
        Write($"{Plugins}/OtherMod/Other.dll", "other");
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

    private async Task<List<string>> ServedUnderTheModAsync(params string[] exclusions)
    {
        List<SyncPath> syncPaths = [new SyncPath(Path: Plugins, Name: "Plugins", Enabled: true)];

        ResolvedProfile profile = ProfileResolver.Resolve(
            "headless", syncPaths, [],
            new Dictionary<string, ProfileOverride>(ProfileResolver.NameComparer)
            {
                ["headless"] = new() { ExclusionsToAdd = [.. exclusions] }
            });

        Dictionary<string, Dictionary<string, ModFile>> hashes =
            await _sync.HashModFilesAsync(profile.SyncPaths, profile);

        return [.. hashes[Plugins].Keys
            .Where(key => key.StartsWith(Mod, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)];
    }

    [Theory]
    [InlineData("BepInEx/plugins/acidphantasm-simpleworkoutqte")]
    [InlineData("BepInEx/plugins/acidphantasm-simpleworkoutqte/")]
    [InlineData("BepInEx/plugins/acidphantasm-simpleworkoutqte/*")]
    [InlineData("BepInEx/plugins/acidphantasm-simpleworkoutqte/**")]
    public async Task An_Excluded_Directory_Is_Not_Advertised_However_It_Is_Spelled(string exclusion)
    {
        Assert.Empty(await ServedUnderTheModAsync(exclusion));
    }

    [Fact]
    public async Task A_Genuinely_Empty_Directory_Is_Still_Advertised()
    {
        // The reason the entry exists: without it the client reads the folder as a removal.
        Directory.CreateDirectory(Path.Combine(_root, Plugins.Replace('/', Path.DirectorySeparatorChar), "Empty"));

        Dictionary<string, Dictionary<string, ModFile>> hashes = await _sync.HashModFilesAsync(
            [new SyncPath(Path: Plugins, Name: "Plugins", Enabled: true)],
            ProfileResolver.Resolve(null, [new SyncPath(Path: Plugins)], [], null));

        ModFile entry = Assert.Contains($"{Plugins}/Empty", hashes[Plugins]);
        Assert.True(entry.Directory);
    }

    [Fact]
    public async Task A_Partly_Excluded_Directory_Still_Serves_The_Rest()
    {
        List<string> served = await ServedUnderTheModAsync($"{Mod}/*.dll");

        Assert.Equal([$"{Mod}/LICENSE", $"{Mod}/nested/data.json"], served);
    }
}
