using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>'enabled' takes true, false or 'auto', in YAML and in the JSON config alike.</summary>
public class EnabledKeywordTests
{
    private readonly ConfigService _configService = new(NullLogger<ConfigService>.Instance, TestPaths.FromCurrentDirectory());

    private SyncPath Parse(string enabled)
    {
        (List<SyncPath> syncPaths, _, _) = _configService.LoadYamlConfig(
            $"""
             syncPaths:
               - path: BepInEx/plugins/Mod
                 enabled: {enabled}
             exclusions: []
             """);

        return Assert.Single(syncPaths);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("'true'", true)]
    [InlineData("'false'", false)]
    public void A_Boolean_Is_Read_As_Written(string written, bool expected)
    {
        SyncPath path = Parse(written);

        Assert.Equal(expected, path.Enabled);
        Assert.False(path.Auto);
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("'auto'")]
    [InlineData("AUTO")]
    public void Auto_Hands_The_Answer_To_The_Server(string written)
    {
        SyncPath path = Parse(written);

        Assert.True(path.Auto);
    }

    [Fact]
    public void Anything_Else_Is_Refused_By_Name()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Parse("maybe"));

        Assert.Contains("BepInEx/plugins/Mod", error.Message, StringComparison.Ordinal);
        Assert.Contains("auto", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Json_Reads_It_The_Same_Way()
    {
        string root = Directory.CreateTempSubdirectory("narconet-enabled").FullName;

        try
        {
            string modDir = Path.Combine(root, "SPT_Runtime", "user", "mods", "NarcoNet-Server");
            Directory.CreateDirectory(modDir);
            await File.WriteAllTextAsync(Path.Combine(modDir, "config.json"),
                """
                { "syncPaths": [ { "path": "BepInEx/plugins/Mod", "enabled": "auto" } ], "exclusions": [] }
                """);

            NarcoNetConfig config =
                await new ConfigService(NullLogger<ConfigService>.Instance, TestPaths.Stock(root)).LoadConfigAsync(modDir);

            Assert.True(Assert.Single(config.SyncPaths, sp => sp.Path == "BepInEx/plugins/Mod").Auto);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { /* best effort */ }
        }
    }
}
