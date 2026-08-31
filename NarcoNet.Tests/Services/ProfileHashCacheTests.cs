using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Hashes are cached, and profiles make that cache dangerous: two profiles can share a sync path
///     while excluding different files inside it. These tests pin the two ways the cache can lie —
///     serving one profile's file list to another, and serving a partial answer for a path the
///     cached entry was never computed for.
/// </summary>
public class ProfileHashCacheTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-hashcache").FullName;
    private readonly SyncService _syncService;
    private readonly string _originalCwd = Directory.GetCurrentDirectory();

    public ProfileHashCacheTests()
    {
        _syncService = new SyncService(NullLogger<SyncService>.Instance, TestPaths.Stock(_root));

        string serverDir = Path.Combine(_root, "SPT_Runtime");
        Directory.CreateDirectory(serverDir);

        Directory.CreateDirectory(Path.Combine(_root, "BepInEx", "plugins"));
        File.WriteAllText(Path.Combine(_root, "BepInEx", "plugins", "keep.dll"), "keep");
        File.WriteAllText(Path.Combine(_root, "BepInEx", "plugins", "uimod.dll"), "uimod");

        Directory.CreateDirectory(Path.Combine(_root, "BepInEx", "patchers"));
        File.WriteAllText(Path.Combine(_root, "BepInEx", "patchers", "patch.dll"), "patch");

        Directory.SetCurrentDirectory(serverDir);
    }

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_originalCwd);
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private static readonly SyncPath Plugins = new(Path: "BepInEx/plugins");
    private static readonly SyncPath Patchers = new(Path: "BepInEx/patchers");

    private static ResolvedProfile Profile(string name, List<SyncPath> paths, params string[] exclusions) =>
        new(name, name.Length == 0 ? ProfileOutcome.Base : ProfileOutcome.Applied, paths, [.. exclusions], []);

    [Fact]
    public async Task Profiles_With_Different_Exclusions_Do_Not_Share_Cached_Hashes()
    {
        // The poisoning case: without per-profile keying, whichever profile hashed first would
        // decide what the other one sees.
        ResolvedProfile player = Profile(string.Empty, [Plugins]);
        ResolvedProfile headless = Profile("headless", [Plugins], "BepInEx/plugins/uimod.dll");

        var playerFiles = await _syncService.HashModFilesAsync([Plugins], player);
        var headlessFiles = await _syncService.HashModFilesAsync([Plugins], headless);

        Assert.Equal(2, playerFiles["BepInEx/plugins"].Count);
        Assert.Single(headlessFiles["BepInEx/plugins"]);
        Assert.DoesNotContain(headlessFiles["BepInEx/plugins"].Keys,
            k => k.EndsWith("uimod.dll", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Order_Of_Requests_Does_Not_Change_The_Answer()
    {
        ResolvedProfile player = Profile(string.Empty, [Plugins]);
        ResolvedProfile headless = Profile("headless", [Plugins], "BepInEx/plugins/uimod.dll");

        var headlessFirst = await _syncService.HashModFilesAsync([Plugins], headless);
        var playerSecond = await _syncService.HashModFilesAsync([Plugins], player);

        Assert.Single(headlessFirst["BepInEx/plugins"]);
        Assert.Equal(2, playerSecond["BepInEx/plugins"].Count);
    }

    [Fact]
    public async Task A_Path_Missing_From_The_Cached_Entry_Is_Still_Computed()
    {
        // Previously the cache was populated from the first request only, and later requests were
        // filtered against it — so a client asking for a path the first client had disabled got an
        // empty set for it, which reads downstream as "the server deleted everything here".
        ResolvedProfile profile = Profile(string.Empty, [Plugins, Patchers]);

        var first = await _syncService.HashModFilesAsync([Plugins], profile);
        var second = await _syncService.HashModFilesAsync([Patchers], profile);

        Assert.Single(first);
        Assert.Single(second);
        Assert.Single(second["BepInEx/patchers"]);
    }

    [Fact]
    public async Task Cached_Results_Only_Contain_The_Requested_Paths()
    {
        ResolvedProfile profile = Profile(string.Empty, [Plugins, Patchers]);

        await _syncService.HashModFilesAsync([Plugins, Patchers], profile);
        var pluginsOnly = await _syncService.HashModFilesAsync([Plugins], profile);

        Assert.Single(pluginsOnly);
        Assert.True(pluginsOnly.ContainsKey("BepInEx/plugins"));
    }

    [Fact]
    public async Task Invalidation_Clears_Every_Profile()
    {
        ResolvedProfile headless = Profile("headless", [Plugins], "BepInEx/plugins/uimod.dll");

        await _syncService.HashModFilesAsync([Plugins], headless);

        File.WriteAllText(Path.Combine(_root, "BepInEx", "plugins", "added-later.dll"), "new");
        _syncService.InvalidateHashCache();

        var afterChange = await _syncService.HashModFilesAsync([Plugins], headless);

        Assert.Equal(2, afterChange["BepInEx/plugins"].Count);
    }

    /// <summary>Move the service's clock forward without waiting for it.</summary>
    private void Age(TimeSpan by)
    {
        DateTime now = DateTime.UtcNow + by;
        _syncService.UtcNow = () => now;
    }

    /// <summary>
    ///     The watcher is the fast path, not the guarantee — a bind mount that does not propagate
    ///     inotify leaves it silent forever. Without an expiry the cache would serve the same answer
    ///     until the server restarted.
    /// </summary>
    [Fact]
    public async Task A_Cached_Entry_Past_Its_Age_Is_Recomputed_Without_Any_Invalidation()
    {
        ResolvedProfile profile = Profile(string.Empty, [Plugins]);

        var before = await _syncService.HashModFilesAsync([Plugins], profile);
        Assert.Equal(2, before["BepInEx/plugins"].Count);

        // Deliberately no InvalidateHashCache: this is the change the watcher never saw.
        File.WriteAllText(Path.Combine(_root, "BepInEx", "plugins", "added-later.dll"), "new");
        Age(_syncService.MaxCacheAge);

        var after = await _syncService.HashModFilesAsync([Plugins], profile);

        Assert.Equal(3, after["BepInEx/plugins"].Count);
    }

    [Fact]
    public async Task A_Cached_Entry_Within_Its_Age_Is_Still_Served()
    {
        ResolvedProfile profile = Profile(string.Empty, [Plugins]);

        await _syncService.HashModFilesAsync([Plugins], profile);

        File.WriteAllText(Path.Combine(_root, "BepInEx", "plugins", "added-later.dll"), "new");
        Age(_syncService.MaxCacheAge - TimeSpan.FromSeconds(1));

        var after = await _syncService.HashModFilesAsync([Plugins], profile);

        Assert.Equal(2, after["BepInEx/plugins"].Count);
    }

    /// <summary>
    ///     Expiry replaces an entry rather than extending it. Carrying a stale entry's coverage
    ///     forward would recompute paths this client never asked for.
    /// </summary>
    [Fact]
    public async Task Expiry_Narrows_The_Entry_To_What_Was_Asked_For()
    {
        ResolvedProfile profile = Profile(string.Empty, [Plugins, Patchers]);

        await _syncService.HashModFilesAsync([Plugins, Patchers], profile);
        Age(_syncService.MaxCacheAge);

        var pluginsOnly = await _syncService.HashModFilesAsync([Plugins], profile);
        Assert.Single(pluginsOnly);

        // Patchers left the entry with the expiry, so asking for it again recomputes rather than
        // being served an empty set.
        var patchersAgain = await _syncService.HashModFilesAsync([Patchers], profile);
        Assert.Single(patchersAgain["BepInEx/patchers"]);
    }

    /// <summary>
    ///     An out-of-date client is handed a profile carrying the self-update path alone, under the
    ///     same cache key as everyone else on that profile. Its computation walks only that path, so
    ///     an entry that took its coverage from a fuller one would claim paths nothing had walked.
    ///
    ///     The client that asked for them next is not gated, so nothing withholds the removals it
    ///     would draw from an empty answer: it would delete every synced mod on the install.
    /// </summary>
    [Fact]
    public async Task A_Gated_Client_Does_Not_Empty_The_Entry_For_Everyone_Else()
    {
        ResolvedProfile everything = Profile(string.Empty, [Plugins, Patchers]);
        ResolvedProfile gated = Profile(string.Empty, [Patchers]);

        // A current client warms the entry, covering the paths it had switched on.
        await _syncService.HashModFilesAsync([Plugins], everything);

        // Then one too old to be served the rest asks for the one path it is offered. It is not in
        // the warm entry, so this recomputes — over the single path this profile carries.
        var narrow = await _syncService.HashModFilesAsync([Patchers], gated);
        Assert.Single(narrow["BepInEx/patchers"]);

        var afterwards = await _syncService.HashModFilesAsync([Plugins, Patchers], everything);

        Assert.Equal(2, afterwards["BepInEx/plugins"].Count);
        Assert.Single(afterwards["BepInEx/patchers"]);
    }
}
