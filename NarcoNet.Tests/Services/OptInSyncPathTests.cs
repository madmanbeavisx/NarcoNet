using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     A sync path that is off by default is advertised anyway, so a client can switch it on.
///
///     The part that is easy to get wrong is what happens to its files while it is off. They sit
///     inside a catch-all — that is the whole shape of an SPT install — so if the walk skips the
///     opt-in path, the catch-all above it picks its files up and serves them to everyone. The mod
///     would then be installed on every client regardless, and the toggle would appear to do
///     nothing. So an inactive path is still walked, and still claims its files; it is only the
///     hashing and the serving that are skipped.
/// </summary>
public class OptInSyncPathTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-optin").FullName;
    private readonly SyncService _syncService;
    private readonly string _originalCwd = Directory.GetCurrentDirectory();

    private const string Plugins = "BepInEx/plugins";
    private const string OptInMod = "BepInEx/plugins/FancyMod";

    public OptInSyncPathTests()
    {
        _syncService = new SyncService(NullLogger<SyncService>.Instance, TestPaths.Stock(_root));

        string serverDir = Path.Combine(_root, "SPT_Runtime");
        Directory.CreateDirectory(serverDir);

        Directory.CreateDirectory(Path.Combine(_root, "BepInEx", "plugins", "FancyMod"));
        File.WriteAllText(Path.Combine(_root, "BepInEx", "plugins", "everyone.dll"), "everyone");
        File.WriteAllText(Path.Combine(_root, "BepInEx", "plugins", "FancyMod", "fancy.dll"), "fancy");

        Directory.SetCurrentDirectory(serverDir);
    }

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_originalCwd);
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    // Longest-first, as ConfigService orders them: the specific path claims before the catch-all.
    private static readonly List<SyncPath> Configured =
    [
        new(Path: OptInMod, Name: "Fancy Mod", Enabled: false),
        new(Path: Plugins),
    ];

    private static ResolvedProfile Profile() =>
        new(string.Empty, ProfileOutcome.Base, Configured, [], []);

    private Task<Dictionary<string, Dictionary<string, ModFile>>> HashAsync(params string[] requested) =>
        _syncService.HashModFilesAsync(
            Configured.Where(sp => requested.Contains(sp.Path)).ToList(), Profile());

    /// <summary>The leak this whole design exists to prevent.</summary>
    [Fact]
    public async Task AnOptInMod_DoesNotReachAClientThatDidNotAskForIt()
    {
        var hashes = await HashAsync(Plugins);

        Assert.DoesNotContain(hashes[Plugins].Keys, key => key.Contains("FancyMod", StringComparison.Ordinal));
        Assert.Contains(hashes[Plugins].Keys, key => key.EndsWith("everyone.dll", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AClientThatAsksForIt_GetsIt()
    {
        var hashes = await HashAsync(Plugins, OptInMod);

        Assert.Contains(hashes[OptInMod].Keys, key => key.EndsWith("fancy.dll", StringComparison.Ordinal));
    }

    /// <summary>
    ///     Even when the opt-in path is switched on, its files belong to it and not to the catch-all,
    ///     so the two listings never both carry the same file.
    /// </summary>
    [Fact]
    public async Task ItsFilesAreAttributedToItRatherThanToTheCatchAll()
    {
        var hashes = await HashAsync(Plugins, OptInMod);

        Assert.DoesNotContain(hashes[Plugins].Keys, key => key.Contains("FancyMod", StringComparison.Ordinal));
    }

    /// <summary>
    ///     The client's own removal logic is "local files the server does not list", so an opt-in
    ///     path a client did not ask for must be absent from the response, not present and empty.
    ///     Empty would read as "the server deleted everything here".
    /// </summary>
    [Fact]
    public async Task APathNotAskedFor_IsAbsentRatherThanEmpty()
    {
        var hashes = await HashAsync(Plugins);

        Assert.False(hashes.ContainsKey(OptInMod));
    }

    [Fact]
    public async Task SwitchingItOnLater_DoesNotDependOnWhatAnEarlierClientAskedFor()
    {
        // The first request populates the cache with only the catch-all covered; the second must
        // still get a real answer for the opt-in path rather than the cached omission.
        await HashAsync(Plugins);

        var second = await HashAsync(Plugins, OptInMod);

        Assert.Single(second[OptInMod]);
    }
}
