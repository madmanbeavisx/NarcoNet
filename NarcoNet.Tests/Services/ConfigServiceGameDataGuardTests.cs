using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Services;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Syncing a whole game-owned directory can brick a client: removals are "local files the
///     server does not have", so a server without that directory tells clients to delete their own
///     engine assemblies. The config validator must refuse those paths outright, while still
///     allowing single-file targets, for a mod that has to put one file there.
/// </summary>
public class ConfigServiceGameDataGuardTests : IDisposable
{
    private readonly ConfigService _configService = new(NullLogger<ConfigService>.Instance, TestPaths.FromCurrentDirectory());
    private readonly string _dir = Directory.CreateTempSubdirectory("narconet-guard").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private async Task<Exception?> LoadWithSyncPathAsync(string syncPath)
    {
        string yaml = $"""
                       syncPaths:
                         - {syncPath}
                       exclusions: []
                       """;
        await File.WriteAllTextAsync(Path.Combine(_dir, "config.yaml"), yaml);
        return await Record.ExceptionAsync(() => _configService.LoadConfigAsync(_dir));
    }

    [Theory]
    [InlineData("EscapeFromTarkov_Data")]
    [InlineData("EscapeFromTarkov_Data/")]
    [InlineData("EscapeFromTarkov_Data/Managed")]
    [InlineData("EscapeFromTarkov_Data/Managed/")]
    [InlineData("EscapeFromTarkov_Data/StreamingAssets")]
    [InlineData(@"EscapeFromTarkov_Data\Managed")]
    public async Task Whole_Game_Data_Directories_Are_Rejected(string syncPath)
    {
        Exception? ex = await LoadWithSyncPathAsync(syncPath);

        Assert.IsType<InvalidOperationException>(ex);
        Assert.Contains("would sync a whole game-owned directory", ex!.Message, StringComparison.Ordinal);
        // The error must tell the admin what to do instead, not just say no.
        Assert.Contains("Target individual files instead", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(".")]
    [InlineData("./")]
    public async Task Game_Root_Itself_Is_Rejected(string syncPath)
    {
        Exception? ex = await LoadWithSyncPathAsync(syncPath);

        Assert.IsType<InvalidOperationException>(ex);
        Assert.Contains("targets the game root itself", ex!.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("EscapeFromTarkov_Data/Managed/Unity.VectorGraphics.dll")]
    [InlineData("EscapeFromTarkov_Data/Managed/Unity.InternalAPIEngineBridge.003.dll")]
    public async Task Single_Files_Under_Game_Data_Are_Allowed(string syncPath)
    {
        // This is the supported shape for shipping a mod's extra assemblies — it must keep working,
        // including for a server that does not have the file yet (it only warns in that case).
        Assert.Null(await LoadWithSyncPathAsync(syncPath));
    }

    [Theory]
    [InlineData("BepInEx/plugins")]
    [InlineData("BepInEx/patchers")]
    [InlineData("SPT_Runtime/user/mods")]
    public async Task Ordinary_Sync_Paths_Are_Unaffected(string syncPath)
    {
        Assert.Null(await LoadWithSyncPathAsync(syncPath));
    }

    [Theory]
    [InlineData("BepInEx/plugins/*")]
    [InlineData("BepInEx/plugins/**")]
    [InlineData("BepInEx/plugins/Dynamic?aps")]
    [InlineData("BepInEx/plugins/{a,b}")]
    [InlineData("EscapeFromTarkov_Data/Managed/*.dll")]
    public async Task Wildcards_In_SyncPaths_Are_Rejected(string syncPath)
    {
        // syncPaths are literal; a wildcard resolves to a directory that cannot exist, so it used
        // to silently sync nothing. Reported by a user who assumed globs worked here.
        Exception? ex = await LoadWithSyncPathAsync(syncPath);

        Assert.IsType<InvalidOperationException>(ex);
        Assert.Contains("syncPaths are literal paths", ex!.Message, StringComparison.Ordinal);
        Assert.Contains("only supported in 'exclusions'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Shipped_Template_Passes_Its_Own_Guard()
    {
        // A server that refused its own default config would never start for a new admin.
        await File.WriteAllTextAsync(Path.Combine(_dir, "config.yaml"), ConfigService.DefaultYamlConfig);

        Assert.Null(await Record.ExceptionAsync(() => _configService.LoadConfigAsync(_dir)));
    }
}
