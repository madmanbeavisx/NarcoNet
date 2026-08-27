using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;

namespace NarcoNet.Tests.Services;

/// <summary>
///     'strictPaths' turns the warning about two files differing only in case into a refusal to sync.
///     Off unless asked for: one stray file would otherwise stop every client syncing every mod.
/// </summary>
public class StrictPathsConfigTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-strict").FullName;

    private string ModDir => Path.Combine(_root, "SPT_Runtime", "user", "mods", "NarcoNet-Server");

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private async Task<NarcoNetConfig> LoadAsync(string fileName, string text)
    {
        Directory.CreateDirectory(ModDir);
        TestMigrations.AlreadyApplied(ModDir);
        await File.WriteAllTextAsync(Path.Combine(ModDir, fileName), text);

        return await new ConfigService(NullLogger<ConfigService>.Instance, TestPaths.Stock(_root))
            .LoadConfigAsync(ModDir);
    }

    [Fact]
    public async Task It_Is_Off_When_The_Config_Does_Not_Mention_It()
    {
        NarcoNetConfig config = await LoadAsync("config.yaml", """
                                                               syncPaths:
                                                                 - BepInEx/plugins
                                                               exclusions: []
                                                               """);

        Assert.False(config.StrictPaths);
    }

    [Fact]
    public async Task It_Is_Off_In_The_Shipped_Template()
    {
        // Documented there, but commented out — the default has to stay the forgiving one.
        NarcoNetConfig config = await LoadAsync("config.yaml", ConfigService.DefaultYamlConfig);

        Assert.False(config.StrictPaths);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public async Task It_Is_Read_From_Yaml(string written, bool expected)
    {
        NarcoNetConfig config = await LoadAsync("config.yaml", $"""
                                                                strictPaths: {written}
                                                                syncPaths:
                                                                  - BepInEx/plugins
                                                                exclusions: []
                                                                """);

        Assert.Equal(expected, config.StrictPaths);
    }

    [Fact]
    public async Task It_Is_Read_From_Json_Too()
    {
        NarcoNetConfig config = await LoadAsync("config.json", """
                                                               {
                                                                 "strictPaths": true,
                                                                 "syncPaths": ["BepInEx/plugins"],
                                                                 "exclusions": []
                                                               }
                                                               """);

        Assert.True(config.StrictPaths);
    }

    /// <summary>
    ///     YamlDotNet rejects a key the config record does not declare, so shipping the option in the
    ///     template without the property behind it would break every config that copied it.
    /// </summary>
    [Fact]
    public async Task Writing_It_Out_Does_Not_Break_The_Rest_Of_The_Config()
    {
        NarcoNetConfig config = await LoadAsync("config.yaml", """
                                                               strictPaths: true
                                                               syncPaths:
                                                                 - BepInEx/plugins
                                                                 - BepInEx/patchers
                                                               exclusions:
                                                                 - BepInEx/plugins/spt
                                                               """);

        Assert.True(config.StrictPaths);
        Assert.Equal(2, config.SyncPaths.Count);
        Assert.Contains("BepInEx/plugins/spt", config.Exclusions);
    }
}
