using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     The hash dump is written into the mod's own folder, inside 'SPT_Runtime/user/mods'. A server
///     syncing that path watches it, so writing the dump used to invalidate — a second later — the
///     very cache the computation had just filled, leaving it permanently cold. Exclusions cannot
///     cover this: they are matched while walking, and a watcher event is not a walk.
/// </summary>
public class FileWatcherDiagnosticsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-watcher").FullName;
    private readonly SyncService _syncService;
    private readonly FileWatcherService _watcher;

    private const string ModsPath = "SPT_Runtime/user/mods";

    private static readonly SyncPath[] Paths = [new(Path: ModsPath)];

    private string ModsDir => Path.Combine(_root, "SPT_Runtime", "user", "mods");

    public FileWatcherDiagnosticsTests()
    {
        ServerPathService paths = TestPaths.Stock(_root);
        _syncService = new SyncService(NullLogger<SyncService>.Instance, paths);
        _watcher = new FileWatcherService(NullLogger<FileWatcherService>.Instance, _syncService, paths);

        Directory.CreateDirectory(Path.Combine(ModsDir, "SomeMod"));
        File.WriteAllText(Path.Combine(ModsDir, "SomeMod", "package.json"), "{}");

        // The mod folder exists before the server starts — SPT loaded the mod out of it. Only the
        // data folder inside it is NarcoNet's to create.
        string modDir = Path.Combine(ModsDir, "NarcoNet-Server");
        Directory.CreateDirectory(modDir);
        File.WriteAllText(Path.Combine(modDir, "NarcoNet.Server.dll"), "x");

        _syncService.DiagnosticsDirectory = Path.Combine(modDir, "data");
        _watcher.StartWatching([.. Paths]);
    }

    public void Dispose()
    {
        _watcher.Dispose();
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private async Task<Dictionary<string, ModFile>> HashAsync() =>
        (await _syncService.HashModFilesAsync([.. Paths], Profile()))[ModsPath];

    private static ResolvedProfile Profile() =>
        new(string.Empty, ProfileOutcome.Base, [.. Paths], [], []);

    /// <summary>The debounce is 1s; anything past it has either fired or never will.</summary>
    private static Task SettleAsync() => Task.Delay(2000);

    [Fact]
    public async Task Writing_The_Dump_Does_Not_Invalidate_The_Cache_It_Just_Filled()
    {
        // Hashing writes the dump into the watched tree, which is the whole problem.
        Dictionary<string, ModFile> first = await HashAsync();
        Assert.DoesNotContain(first.Keys, k => k.Contains("NarcoNet_KnownFiles", StringComparison.Ordinal));

        await SettleAsync();

        // A recomputation would pick the dump up, since nothing here excludes it. Getting the same
        // listing back means the entry survived, which is the point.
        Dictionary<string, ModFile> second = await HashAsync();
        Assert.Equal(first.Keys.Order(), second.Keys.Order());
    }

    [Fact]
    public async Task A_Real_Change_Still_Invalidates_The_Cache()
    {
        await HashAsync();

        await File.WriteAllTextAsync(Path.Combine(ModsDir, "SomeMod", "added.json"), "{}");

        // Poll rather than sleep once: the debounce is a floor, not a promise.
        var seen = false;
        for (var attempt = 0; attempt < 20 && !seen; attempt++)
        {
            await Task.Delay(250);
            seen = (await HashAsync()).ContainsKey($"{ModsPath}/SomeMod/added.json");
        }

        Assert.True(seen, "the watcher never invalidated the cache for a genuine change");
    }
}
