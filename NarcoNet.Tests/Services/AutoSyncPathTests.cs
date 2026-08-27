using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     'enabled: auto' lets a config ship a path for a mod the admin may not have.
///
///     Off where the server has nothing behind the path: it is advertised as an unticked option, no
///     client is asked to do anything, and one that installed the mod itself keeps it.
///
///     On where the files are there, and on where they are gone but this server has served them —
///     that second case is a server which has lost sight of its own files, and switching the path off
///     would uninstall the mod from every client. Left on, the client's full-wipe guard sees the empty
///     listing and refuses.
/// </summary>
public class AutoSyncPathTests : IDisposable
{
    private const string Managed = "EscapeFromTarkov_Data/Managed";
    private const string Assembly = Managed + "/Unity.VectorGraphics.dll";

    private readonly string _root = Directory.CreateTempSubdirectory("narconet-auto").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private string ModDir => Path.Combine(_root, "SPT_Runtime", "user", "mods", "NarcoNet-Server");

    private static readonly string Yaml =
        $"""
         syncPaths:
           - BepInEx/plugins
           - name: "DynamicMaps"
             path: {Assembly}
             enabled: auto
         exclusions:
           - '**/*.log'
         """;

    private void ServerHoldsTheAssembly()
    {
        Directory.CreateDirectory(Path.Combine(_root, "EscapeFromTarkov_Data", "Managed"));
        File.WriteAllText(Path.Combine(_root, "EscapeFromTarkov_Data", "Managed", "Unity.VectorGraphics.dll"), "asm");
    }

    private void ServerLosesTheAssembly() =>
        File.Delete(Path.Combine(_root, "EscapeFromTarkov_Data", "Managed", "Unity.VectorGraphics.dll"));

    /// <summary>One load is one server start, so calling it twice is a restart.</summary>
    private async Task<SyncPath> LoadAsync()
    {
        Directory.CreateDirectory(ModDir);
        await File.WriteAllTextAsync(Path.Combine(ModDir, "config.yaml"), Yaml);

        NarcoNetConfig config =
            await new ConfigService(NullLogger<ConfigService>.Instance, TestPaths.Stock(_root)).LoadConfigAsync(ModDir);

        return Assert.Single(config.SyncPaths, sp => sp.Path == Assembly);
    }

    [Fact]
    public async Task A_Server_Without_The_File_Serves_Nothing_And_Keeps_Asking()
    {
        SyncPath path = await LoadAsync();

        Assert.False(path.Enabled);

        // Still Auto, so a file arriving later is picked up without a restart.
        Assert.True(path.Auto);
    }

    [Fact]
    public async Task A_Server_With_The_File_Serves_It()
    {
        ServerHoldsTheAssembly();

        SyncPath path = await LoadAsync();

        Assert.True(path.Enabled);
    }

    /// <summary>
    ///     The regression that makes the whole thing work: served-paths.json records every configured
    ///     path on every start, so "have I seen this path before" is not the question — "have I ever
    ///     had files behind it" is.
    /// </summary>
    [Fact]
    public async Task Restarting_Without_The_File_Does_Not_Make_It_Look_Served()
    {
        await LoadAsync();
        SyncPath path = await LoadAsync();

        Assert.False(path.Enabled);
        Assert.True(path.Auto);
    }

    [Fact]
    public async Task A_Server_That_Has_Served_It_Keeps_The_Path_On_When_The_File_Goes()
    {
        ServerHoldsTheAssembly();
        await LoadAsync();

        ServerLosesTheAssembly();
        SyncPath path = await LoadAsync();

        Assert.True(path.Enabled, "switching it off here would uninstall the mod from every client");

        // No longer auto: disk has stopped being the question, so the empty listing reaches the
        // client's full-wipe guard exactly as a plain enabled path would.
        Assert.False(path.Auto);
    }

    [Fact]
    public async Task An_Enabled_Auto_Path_Is_Never_Enforced_Into_Existence()
    {
        SyncPath path = await LoadAsync();

        Assert.False(path.Enforced);
    }
}
