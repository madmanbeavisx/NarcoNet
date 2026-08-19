using System.Text.RegularExpressions;

using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     A sync path may target a single file rather than a directory. This is how mods that
///     install assemblies outside BepInEx (e.g. EscapeFromTarkov_Data/Managed) are synced
///     without exposing the whole folder — see the DynamicMaps entries in the config template.
/// </summary>
public class SyncServiceFileTargetTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-filetarget").FullName;
    private readonly SyncService _syncService;

    public SyncServiceFileTargetTests()
    {
        _syncService = new SyncService(NullLogger<SyncService>.Instance, TestPaths.Stock(_root));
    }

    private static List<Regex> Config(params string[] exclusions) =>
        [.. exclusions.Select(Glob.CreateNoEnd)];

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Single_File_Sync_Path_Returns_That_File()
    {
        string managed = Path.Combine(_root, "EscapeFromTarkov_Data", "Managed");
        Directory.CreateDirectory(managed);
        string dll = Path.Combine(managed, "Unity.VectorGraphics.dll");
        await File.WriteAllTextAsync(dll, "not a real assembly");

        List<string> files = await _syncService.GetFilesInDirectoryAsync(_root, dll, Config());

        Assert.Equal([dll], files);
    }

    [Fact]
    public async Task Single_File_Sync_Path_Handles_Dots_In_Name()
    {
        // Reported as "fails especially if the file name has dots in it" — the real cause was
        // file-vs-directory, but keep the dotted name covered so the claim stays disproved.
        string managed = Path.Combine(_root, "EscapeFromTarkov_Data", "Managed");
        Directory.CreateDirectory(managed);
        string dll = Path.Combine(managed, "Unity.InternalAPIEngineBridge.003.dll");
        await File.WriteAllTextAsync(dll, "not a real assembly");

        List<string> files = await _syncService.GetFilesInDirectoryAsync(_root, dll, Config());

        Assert.Equal([dll], files);
    }

    [Fact]
    public async Task Directory_Sync_Path_Still_Recurses()
    {
        string plugins = Path.Combine(_root, "BepInEx", "plugins");
        Directory.CreateDirectory(Path.Combine(plugins, "SomeMod"));
        await File.WriteAllTextAsync(Path.Combine(plugins, "top.dll"), "x");
        await File.WriteAllTextAsync(Path.Combine(plugins, "SomeMod", "nested.dll"), "x");

        List<string> files = await _syncService.GetFilesInDirectoryAsync(_root, plugins, Config());

        Assert.Equal(2, files.Count);
        Assert.Contains(files, f => f.EndsWith("top.dll", StringComparison.Ordinal));
        Assert.Contains(files, f => f.EndsWith("nested.dll", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Missing_Sync_Path_Returns_Empty()
    {
        List<string> files = await _syncService.GetFilesInDirectoryAsync(
            _root, Path.Combine(_root, "does", "not", "exist"), Config());

        Assert.Empty(files);
    }

    [Fact]
    public async Task Excluded_Single_File_Is_Still_Returned_When_Targeted_Directly()
    {
        // The admin named this file, so exclusions do not apply — they filter a directory walk, not
        // a path the config points at.
        string managed = Path.Combine(_root, "EscapeFromTarkov_Data", "Managed");
        Directory.CreateDirectory(managed);
        string dll = Path.Combine(managed, "Unity.VectorGraphics.dll");
        await File.WriteAllTextAsync(dll, "x");

        List<string> files = await _syncService.GetFilesInDirectoryAsync(
            _root, dll, Config("**/*.dll"));

        Assert.Equal([dll], files);
    }
}
