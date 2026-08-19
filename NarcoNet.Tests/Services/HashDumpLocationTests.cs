using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     The diagnostic dump used to be written to the server's working directory. In a container that
///     is part of the installed image and is not writable by the user the server drops to, so every
///     hash computation produced an access-denied stack trace. It now goes in the mod's own data
///     folder, which is writable in every deployment.
/// </summary>
public class HashDumpLocationTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-dump").FullName;
    private readonly SyncService _syncService;
    private readonly string _originalCwd = Directory.GetCurrentDirectory();

    public HashDumpLocationTests()
    {
        _syncService = new SyncService(NullLogger<SyncService>.Instance, TestPaths.Stock(_root));

        string serverDir = Path.Combine(_root, "SPT_Runtime");
        Directory.CreateDirectory(serverDir);
        Directory.CreateDirectory(Path.Combine(_root, "BepInEx", "plugins"));
        File.WriteAllText(Path.Combine(_root, "BepInEx", "plugins", "a.dll"), "a");
        Directory.SetCurrentDirectory(serverDir);
    }

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_originalCwd);
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private static ResolvedProfile Profile(string name = "") =>
        new(name, name.Length == 0 ? ProfileOutcome.Base : ProfileOutcome.Applied,
            [new SyncPath(Path: "BepInEx/plugins")], [], []);

    [Fact]
    public async Task The_Dump_Is_Written_To_The_Configured_Data_Directory()
    {
        string dataDir = Path.Combine(_root, "SPT_Runtime", "user", "mods", "NarcoNet-Server", "data");
        _syncService.DiagnosticsDirectory = dataDir;

        await _syncService.HashModFilesAsync([new SyncPath(Path: "BepInEx/plugins")], Profile());

        // Created on demand — the mod ships without it.
        Assert.True(Directory.Exists(dataDir));
        Assert.True(File.Exists(Path.Combine(dataDir, "NarcoNet_KnownFiles.txt")));
    }

    [Fact]
    public async Task Nothing_Is_Written_Beside_The_Server_Executable()
    {
        _syncService.DiagnosticsDirectory =
            Path.Combine(_root, "SPT_Runtime", "user", "mods", "NarcoNet-Server", "data");

        await _syncService.HashModFilesAsync([new SyncPath(Path: "BepInEx/plugins")], Profile());

        // The working directory is read-only in a container deployment; it must stay untouched.
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "SPT_Runtime"), "NarcoNet_KnownFiles*.txt"));
    }

    [Fact]
    public async Task Each_Profile_Gets_Its_Own_Dump()
    {
        string dataDir = Path.Combine(_root, "data");
        _syncService.DiagnosticsDirectory = dataDir;

        await _syncService.HashModFilesAsync([new SyncPath(Path: "BepInEx/plugins")], Profile());
        await _syncService.HashModFilesAsync([new SyncPath(Path: "BepInEx/plugins")], Profile("headless"));

        Assert.True(File.Exists(Path.Combine(dataDir, "NarcoNet_KnownFiles.txt")));
        Assert.True(File.Exists(Path.Combine(dataDir, "NarcoNet_KnownFiles_headless.txt")));
    }

    [Fact]
    public async Task An_Unwritable_Location_Does_Not_Break_Syncing()
    {
        // A file where the directory should be: creating or writing into it must fail.
        string blocked = Path.Combine(_root, "blocked");
        await File.WriteAllTextAsync(blocked, "not a directory");
        _syncService.DiagnosticsDirectory = blocked;

        var hashes = await _syncService.HashModFilesAsync([new SyncPath(Path: "BepInEx/plugins")], Profile());

        // Hashing still produced its result; only the diagnostic aid was lost.
        Assert.Single(hashes);
        Assert.Single(hashes["BepInEx/plugins"]);
    }

    [Fact]
    public async Task A_Failed_Dump_Is_Not_Retried_On_Every_Hash()
    {
        // The reported symptom was a stack trace per hash computation, not a single message.
        string blocked = Path.Combine(_root, "blocked2");
        await File.WriteAllTextAsync(blocked, "not a directory");
        _syncService.DiagnosticsDirectory = blocked;

        await _syncService.HashModFilesAsync([new SyncPath(Path: "BepInEx/plugins")], Profile());
        _syncService.InvalidateHashCache();
        await _syncService.HashModFilesAsync([new SyncPath(Path: "BepInEx/plugins")], Profile());

        // Still a plain file: no attempt replaced it, and the second pass gave up immediately.
        Assert.True(File.Exists(blocked));
        Assert.False(Directory.Exists(blocked));
    }
}
