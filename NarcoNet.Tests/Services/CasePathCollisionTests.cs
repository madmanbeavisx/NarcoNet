using Microsoft.Extensions.Logging;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     A case-sensitive server filesystem can hold two files whose gameroot-relative paths differ
///     only in case. No client can: Windows will not keep both in one directory, and the client folds
///     every path it handles whatever its own OS. Served as-is they collapse client-side to whichever
///     the map happened to yield, re-rolled per run, which reads as a file that re-downloads every
///     other launch.
///
///     These only mean anything on a case-sensitive filesystem, which is where the problem exists at
///     all. CI is Linux; on Windows or macOS the collision cannot be built, so they return early.
/// </summary>
public class CasePathCollisionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-case").FullName;
    private readonly string _originalCwd = Directory.GetCurrentDirectory();
    private readonly CapturingLogger _log = new();
    private readonly SyncService _syncService;

    public CasePathCollisionTests()
    {
        _syncService = new SyncService(_log, TestPaths.Stock(_root));

        Directory.CreateDirectory(Path.Combine(_root, "SPT_Runtime"));
        Directory.CreateDirectory(Plugins);
        Directory.SetCurrentDirectory(Path.Combine(_root, "SPT_Runtime"));
    }

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_originalCwd);
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private string Plugins => Path.Combine(_root, "BepInEx", "plugins");

    private static readonly SyncPath PluginsPath = new(Path: "BepInEx/plugins");

    private static ResolvedProfile Profile() =>
        new(string.Empty, ProfileOutcome.Base, [PluginsPath], [], []);

    /// <summary>
    ///     Write both spellings. Returns false where the filesystem folds them into one file, which
    ///     is the whole reason the server has to care.
    /// </summary>
    private bool TryWriteBothSpellings()
    {
        File.WriteAllText(Path.Combine(Plugins, "Mod.dll"), "upper");
        File.WriteAllText(Path.Combine(Plugins, "mod.dll"), "lower");

        return Directory.GetFiles(Plugins).Length == 2;
    }

    private async Task<Dictionary<string, ModFile>> HashAsync()
    {
        Dictionary<string, Dictionary<string, ModFile>> hashes =
            await _syncService.HashModFilesAsync([PluginsPath], Profile());

        return hashes["BepInEx/plugins"];
    }

    [Fact]
    public async Task Only_One_Of_Two_Spellings_Is_Served()
    {
        if (!TryWriteBothSpellings())
        {
            return;
        }

        Dictionary<string, ModFile> files = await HashAsync();

        Assert.Single(files);
    }

    [Fact]
    public async Task The_Ordinally_First_Spelling_Wins()
    {
        if (!TryWriteBothSpellings())
        {
            return;
        }

        // Ordinal puts uppercase first, so 'Mod.dll' beats 'mod.dll'. The rule matters more than
        // which one it picks: the client folds these together, so an unstable choice means the
        // survivor changes between runs and the file re-downloads for no reason.
        Dictionary<string, ModFile> files = await HashAsync();

        Assert.Equal("BepInEx/plugins/Mod.dll", Assert.Single(files).Key);
    }

    [Fact]
    public async Task Repeated_Hashing_Keeps_Choosing_The_Same_Spelling()
    {
        if (!TryWriteBothSpellings())
        {
            return;
        }

        string first = Assert.Single(await HashAsync()).Key;

        for (int attempt = 0; attempt < 5; attempt++)
        {
            _syncService.InvalidateHashCache();
            Assert.Equal(first, Assert.Single(await HashAsync()).Key);
        }
    }

    [Fact]
    public async Task The_Warning_Names_Both_Spellings_And_Which_One_Clients_Get()
    {
        if (!TryWriteBothSpellings())
        {
            return;
        }

        await HashAsync();

        string warning = Assert.Single(_log.Warnings);

        // The admin needs both halves: what clients are getting, and what is dead weight to remove.
        Assert.Contains("BepInEx/plugins/Mod.dll", warning, StringComparison.Ordinal);
        Assert.Contains("BepInEx/plugins/mod.dll", warning, StringComparison.Ordinal);
        Assert.Contains("served", warning, StringComparison.Ordinal);
        Assert.Contains("removed from the server", warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_Warning_Is_Not_Repeated_Every_Time_The_Cache_Expires()
    {
        if (!TryWriteBothSpellings())
        {
            return;
        }

        await HashAsync();
        _syncService.InvalidateHashCache();
        await HashAsync();

        Assert.Single(_log.Warnings);
    }

    [Fact]
    public async Task Nothing_Is_Warned_About_When_The_Spellings_Are_Distinct()
    {
        File.WriteAllText(Path.Combine(Plugins, "one.dll"), "one");
        File.WriteAllText(Path.Combine(Plugins, "two.dll"), "two");

        Dictionary<string, ModFile> files = await HashAsync();

        Assert.Equal(2, files.Count);
        Assert.Empty(_log.Warnings);
    }

    [Fact]
    public async Task Strict_Paths_Refuses_To_Serve_At_All()
    {
        if (!TryWriteBothSpellings())
        {
            return;
        }

        _syncService.StrictPaths = true;

        // The admin has said they would rather have no sync than a partial one, so this must not
        // quietly fall back to serving one.
        InvalidOperationException error =
            await Assert.ThrowsAsync<InvalidOperationException>(HashAsync);

        Assert.Contains("BepInEx/plugins/Mod.dll", error.Message, StringComparison.Ordinal);
        Assert.Contains("BepInEx/plugins/mod.dll", error.Message, StringComparison.Ordinal);
        Assert.Contains("strictPaths", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Strict_Paths_Serves_Normally_When_There_Is_No_Collision()
    {
        File.WriteAllText(Path.Combine(Plugins, "one.dll"), "one");
        _syncService.StrictPaths = true;

        Assert.Single(await HashAsync());
    }

    private sealed class CapturingLogger : ILogger<SyncService>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }
}
