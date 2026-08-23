using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Which sync paths get a watcher at all.
///
///     The watcher used to skip anything not <c>Enabled</c>, but the config layer already filters to
///     what will be served — so an enforced path that is not on by default was served and never
///     watched, and a change to it stayed invisible until the server restarted.
/// </summary>
public class FileWatcherCoverageTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-watch-cover").FullName;
    private readonly SyncService _syncService;
    private readonly FileWatcherService _watcher;

    private const string PluginsPath = "BepInEx/plugins";

    /// <summary>Served because it is enforced, not because it is on by default.</summary>
    private static readonly SyncPath EnforcedNotEnabled =
        new(Path: PluginsPath, Enabled: false, Enforced: true);

    private string PluginsDir => Path.Combine(_root, "BepInEx", "plugins");

    public FileWatcherCoverageTests()
    {
        ServerPathService paths = TestPaths.Stock(_root);
        _syncService = new SyncService(NullLogger<SyncService>.Instance, paths);
        _watcher = new FileWatcherService(NullLogger<FileWatcherService>.Instance, _syncService, paths);

        Directory.CreateDirectory(PluginsDir);
        File.WriteAllText(Path.Combine(PluginsDir, "keep.dll"), "keep");
    }

    public void Dispose()
    {
        _watcher.Dispose();
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private async Task<Dictionary<string, ModFile>> HashAsync(SyncPath syncPath) =>
        (await _syncService.HashModFilesAsync(
            [syncPath],
            new ResolvedProfile(string.Empty, ProfileOutcome.Base, [syncPath], [], [])))[PluginsPath];

    [Fact]
    public async Task An_Enforced_Path_That_Is_Not_Enabled_Is_Still_Watched()
    {
        _watcher.StartWatching([EnforcedNotEnabled]);

        await HashAsync(EnforcedNotEnabled);

        await File.WriteAllTextAsync(Path.Combine(PluginsDir, "added.dll"), "new");

        // Poll rather than sleep once: the debounce is a floor, not a promise.
        var seen = false;
        for (var attempt = 0; attempt < 20 && !seen; attempt++)
        {
            await Task.Delay(250);
            seen = (await HashAsync(EnforcedNotEnabled)).ContainsKey($"{PluginsPath}/added.dll");
        }

        Assert.True(seen, "a change under an enforced sync path never invalidated the cache");
    }

    /// <summary>
    ///     A sync path with nothing behind it yet gets no watcher, because this runs once at startup.
    ///     Starting up must still work, and the cache's own expiry is what covers the path later.
    /// </summary>
    [Fact]
    public void A_Sync_Path_That_Does_Not_Exist_Yet_Does_Not_Stop_Startup()
    {
        SyncPath missing = new(Path: "BepInEx/patchers");

        _watcher.StartWatching([EnforcedNotEnabled, missing]);

        Assert.True(_syncService.MaxCacheAge > TimeSpan.Zero, "the expiry is what covers an unwatched path");
    }
}
