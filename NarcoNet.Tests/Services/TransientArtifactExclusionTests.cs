using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     NarcoNet leaves two markers behind mid-operation: a file it could not replace in place is
///     renamed aside until the next start, and a download in progress writes to its own name. Both
///     sit inside synced trees while the process that made them keeps running — a renamed server mod
///     DLL survives until the admin restarts SPT, which may be days — so both must be invisible to
///     clients.
/// </summary>
public class TransientArtifactExclusionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-transient").FullName;

    private string ModDir => Path.Combine(_root, "SPT_Runtime", "user", "mods", "NarcoNet-Server");

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private async Task<NarcoNetConfig> LoadAsync(string? yaml = null)
    {
        Directory.CreateDirectory(ModDir);
        await File.WriteAllTextAsync(
            Path.Combine(ModDir, "config.yaml"), yaml ?? ConfigService.DefaultYamlConfig);

        return await new ConfigService(NullLogger<ConfigService>.Instance, TestPaths.Stock(_root))
            .LoadConfigAsync(ModDir);
    }

    private static bool Excluded(NarcoNetConfig config, string path) =>
        config.Exclusions.Any(e => Glob.CreateNoEnd(e).IsMatch(path));

    public static TheoryData<string> RenamedFiles =>
    [
        // At the game root, and at every depth below it.
        $"Some.dll{NarcoNetConstants.OldExtension}",
        $"BepInEx/Some.dll{NarcoNetConstants.OldExtension}",
        $"BepInEx/plugins/Some.dll{NarcoNetConstants.OldExtension}",
        $"BepInEx/plugins/Deep/Nested/Some.dll{NarcoNetConstants.OldExtension}",
        // The case this was written for: a server mod NarcoNet renamed because SPT had it mapped.
        $"SPT_Runtime/user/mods/SomeMod/SomeMod.dll{NarcoNetConstants.OldExtension}",
    ];

    [Theory]
    [MemberData(nameof(RenamedFiles))]
    public async Task A_Renamed_File_Is_Never_Served(string path)
    {
        Assert.True(Excluded(await LoadAsync(), path), $"{path} should be excluded");
    }

    [Theory]
    [InlineData("BepInEx/plugins/Some.dll")]
    [InlineData("SPT_Runtime/user/mods/SomeMod/SomeMod.dll")]
    public async Task The_Real_File_Beside_It_Is_Still_Served(string path)
    {
        // The exclusion must catch the marker and nothing else — the whole point is that the
        // replacement still reaches clients.
        Assert.False(Excluded(await LoadAsync(), path), $"{path} should still be served");
    }

    [Fact]
    public async Task A_Download_In_Progress_Is_Never_Served()
    {
        Assert.True(Excluded(await LoadAsync(), $"BepInEx/plugins/Some.dll{NarcoNetConstants.PartExtension}"));
    }

    [Fact]
    public async Task Both_Markers_Are_Excluded_Without_The_Admin_Asking()
    {
        // Not in the template and not the admin's decision: NarcoNet's own invariant.
        NarcoNetConfig config = await LoadAsync("""
                                                syncPaths:
                                                  - BepInEx/plugins
                                                exclusions: []
                                                """);

        Assert.True(Excluded(config, $"BepInEx/plugins/A.dll{NarcoNetConstants.OldExtension}"));
        Assert.True(Excluded(config, $"BepInEx/plugins/A.dll{NarcoNetConstants.PartExtension}"));
    }

    [Fact]
    public async Task An_Admin_Who_Already_Excluded_Them_Does_Not_Get_A_Duplicate()
    {
        NarcoNetConfig config = await LoadAsync($"""
                                                 syncPaths:
                                                   - BepInEx/plugins
                                                 exclusions:
                                                   - "**/*{NarcoNetConstants.OldExtension}"
                                                 """);

        Assert.Equal(
            1,
            config.Exclusions.Count(e => e.Contains(NarcoNetConstants.OldExtension, StringComparison.Ordinal)));
    }
}
