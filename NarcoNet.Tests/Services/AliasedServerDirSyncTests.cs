using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     End to end over a real filesystem shaped like the official Docker image: the server directory
///     on disk is 'spt', while clients must be told 'SPT_Runtime' because that is what their own
///     install has.
///
///     Two things have to hold at once — the paths clients receive are canonical, and the exclusions
///     an admin wrote in canonical form still match the files on disk. The second is the dangerous
///     one: an exclusion that quietly stops matching serves the files it was meant to hold back.
/// </summary>
public class AliasedServerDirSyncTests : IDisposable
{
    private const string ServerMods = "SPT_Runtime/user/mods";

    private readonly string _root = Directory.CreateTempSubdirectory("narconet-alias").FullName;
    private readonly SyncService _sync;
    private readonly ServerPathService _paths;

    public AliasedServerDirSyncTests()
    {
        _paths = TestPaths.Aliased(_root);
        _sync = new SyncService(NullLogger<SyncService>.Instance, _paths);

        // /opt/spt/user/... — the layout the image actually has. Note there is no SPT_Runtime here.
        Write("spt/user/mods/TestMod/Alpha.dll", "alpha");
        Write("spt/user/mods/TestMod/nested/Beta.dll", "beta");
        Write("spt/user/mods/TestMod/run.log", "noisy");
        Write("spt/user/mods/CrashyMod/Crashy.dll", "crashy");
        Write("BepInEx/plugins/Client.dll", "client");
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

    private ResolvedProfile Profile(params string[] exclusions) =>
        new(string.Empty, ProfileOutcome.Base,
            [new SyncPath(Path: ServerMods)], [.. exclusions], [])
        {
            ToDiskPath = _paths.ToDisk,
        };

    private Task<Dictionary<string, Dictionary<string, ModFile>>> HashAsync(ResolvedProfile profile) =>
        _sync.HashModFilesAsync([new SyncPath(Path: ServerMods)], profile);

    [Fact]
    public async Task Files_Under_The_Aliased_Directory_Are_Served_As_Canonical_Paths()
    {
        var hashes = await HashAsync(Profile());

        // The key is the sync path as written in the config...
        Dictionary<string, ModFile> files = Assert.Contains(ServerMods, hashes);

        // ...and every entry under it is canonical too, which is what makes a Windows client write
        // to its own SPT_Runtime/ rather than creating an spt/ folder it has no use for.
        Assert.Contains($"{ServerMods}/TestMod/Alpha.dll", files.Keys);
        Assert.Contains($"{ServerMods}/TestMod/nested/Beta.dll", files.Keys);
        Assert.All(files.Keys, k => Assert.StartsWith(ServerMods + "/", k, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_On_Disk_Name_Never_Reaches_The_Client()
    {
        var hashes = await HashAsync(Profile());

        Assert.All(hashes.Keys, k => Assert.DoesNotContain("spt/", k, StringComparison.OrdinalIgnoreCase));
        Assert.All(hashes[ServerMods].Keys,
            k => Assert.False(k.StartsWith("spt/", StringComparison.OrdinalIgnoreCase),
                $"'{k}' leaks the server's on-disk directory name"));
    }

    [Fact]
    public async Task Hashes_Are_Real_Content_Hashes_Of_The_Aliased_Files()
    {
        var hashes = await HashAsync(Profile());

        ModFile alpha = Assert.Contains($"{ServerMods}/TestMod/Alpha.dll", hashes[ServerMods]);
        string onDisk = Path.Combine(_root, "spt", "user", "mods", "TestMod", "Alpha.dll");

        Assert.False(alpha.Directory);
        Assert.Equal(await FileHash.HashFile(onDisk), alpha.Hash);
    }

    // ---- exclusions -------------------------------------------------------------------------
    //
    // Headless clients use exclusions to keep client-only mods off a machine that crashes on them,
    // so a pattern that silently stops matching is the failure that matters most here.

    [Fact]
    public async Task A_Canonical_File_Exclusion_Still_Matches_Under_The_Alias()
    {
        var hashes = await HashAsync(Profile($"{ServerMods}/TestMod/*.log"));

        Assert.DoesNotContain($"{ServerMods}/TestMod/run.log", hashes[ServerMods].Keys);
        Assert.Contains($"{ServerMods}/TestMod/Alpha.dll", hashes[ServerMods].Keys);
    }

    [Fact]
    public async Task A_Canonical_Directory_Exclusion_Still_Matches_Under_The_Alias()
    {
        // The shape a headless config actually uses: hold back a whole mod folder.
        var hashes = await HashAsync(Profile($"{ServerMods}/CrashyMod"));

        Assert.DoesNotContain(hashes[ServerMods].Keys, k => k.Contains("Crashy", StringComparison.Ordinal));
        Assert.Contains($"{ServerMods}/TestMod/Alpha.dll", hashes[ServerMods].Keys);
    }

    [Fact]
    public async Task A_Depth_Independent_Exclusion_Needs_No_Mapping()
    {
        // '**/...' matches at any depth, so it is unaffected by the first-segment rewrite.
        var hashes = await HashAsync(Profile("**/*.log"));

        Assert.DoesNotContain($"{ServerMods}/TestMod/run.log", hashes[ServerMods].Keys);
    }

    [Fact]
    public async Task Without_The_Mapping_The_Same_Exclusion_Would_Leak()
    {
        // The regression this whole seam exists to prevent: matching canonical patterns against the
        // disk paths the walk produces silently excludes nothing. Written the long way rather than
        // via Profile() precisely because ToDiskPath is what is being removed.
        var unmapped = new ResolvedProfile(string.Empty, ProfileOutcome.Base,
            [new SyncPath(Path: ServerMods)], [$"{ServerMods}/CrashyMod"], []);

        var hashes = await _sync.HashModFilesAsync([new SyncPath(Path: ServerMods)], unmapped);

        Assert.Contains(hashes[ServerMods].Keys, k => k.Contains("Crashy", StringComparison.Ordinal));
    }

    // ---- fetch ------------------------------------------------------------------------------

    [Fact]
    public void A_Canonical_Fetch_Resolves_To_The_Aliased_File()
    {
        string resolved = _sync.SanitizeDownloadPath(
            $"{ServerMods}/TestMod/Alpha.dll", [new SyncPath(Path: ServerMods)]);

        Assert.Equal(Path.Combine(_root, "spt", "user", "mods", "TestMod", "Alpha.dll"), resolved);
        Assert.True(File.Exists(resolved));
    }

    [Fact]
    public void The_On_Disk_Spelling_Is_Refused()
    {
        // One spelling only. 'spt/...' is not rewritten by ToDisk, so it would otherwise resolve
        // inside the sync path root and hand out the same file under a second name.
        Assert.Throws<UnauthorizedAccessException>(() =>
            _sync.SanitizeDownloadPath("spt/user/mods/TestMod/Alpha.dll", [new SyncPath(Path: ServerMods)]));
    }

    [Theory]
    [InlineData("SPT_Runtime/user/mods/../../../etc/passwd")]
    [InlineData("SPT_Runtime/user/mods/../profiles/me.json")]
    [InlineData("BepInEx/plugins/Client.dll")]
    public void Anything_Outside_The_Sync_Paths_Is_Refused(string requested)
    {
        Assert.Throws<UnauthorizedAccessException>(() =>
            _sync.SanitizeDownloadPath(requested, [new SyncPath(Path: ServerMods)]));
    }

    [Fact]
    public void Traversal_Back_Into_A_Sync_Path_Still_Resolves_Inside_It()
    {
        // Resolution happens before containment, so a '..' that lands back inside is not an escape.
        string resolved = _sync.SanitizeDownloadPath(
            $"{ServerMods}/CrashyMod/../TestMod/Alpha.dll", [new SyncPath(Path: ServerMods)]);

        Assert.Equal(Path.Combine(_root, "spt", "user", "mods", "TestMod", "Alpha.dll"), resolved);
    }
}
