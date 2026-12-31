using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;
using NarcoNet.Utilities.Settings;

namespace NarcoNet.Tests.Services;

/// <summary>
///     An existing config.yaml is never overwritten — an admin's sync paths and profiles are
///     irreplaceable — which means options added in a later release would otherwise be invisible to
///     everyone who already had one. The sample is the answer: the full documented defaults for the
///     installed version, rewritten every start so it cannot describe a version nobody is running.
/// </summary>
public class SampleConfigTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-sample").FullName;

    private string ModDir => Path.Combine(_root, "SPT_Runtime", "user", "mods", "NarcoNet-Server");
    private string SamplePath => Path.Combine(ModDir, "config.yaml.sample");
    private string ConfigPath => Path.Combine(ModDir, "config.yaml");

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private async Task<NarcoNetConfig> LoadAsync(string? yaml = null)
    {
        Directory.CreateDirectory(ModDir);
        if (yaml != null)
        {
            await File.WriteAllTextAsync(ConfigPath, yaml);
        }

        return await new ConfigService(NullLogger<ConfigService>.Instance, TestPaths.Stock(_root))
            .LoadConfigAsync(ModDir);
    }

    [Fact]
    public async Task TheSampleIsWrittenOnAFirstRun()
    {
        await LoadAsync();

        Assert.True(File.Exists(SamplePath));
    }

    [Fact]
    public async Task TheSampleIsWrittenBesideAConfigThatAlreadyExists()
    {
        // The case it exists for: the admin has a config from an older release and would otherwise
        // never learn what was added since.
        await LoadAsync("""
                        syncPaths:
                          - BepInEx/plugins
                        exclusions: []
                        """);

        Assert.True(File.Exists(SamplePath));
    }

    [Fact]
    public async Task TheSampleSaysItIsNotYourSettings()
    {
        await LoadAsync();

        string sample = await File.ReadAllTextAsync(SamplePath);

        Assert.Contains("SAMPLE CONFIG", sample, StringComparison.Ordinal);
        Assert.Contains("never reads this file", sample, StringComparison.Ordinal);
        Assert.Contains("rewritten", sample, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSampleIsOverwrittenEveryStart()
    {
        await LoadAsync();
        await File.WriteAllTextAsync(SamplePath, "someone edited the reference copy");

        await LoadAsync();

        Assert.DoesNotContain("someone edited", await File.ReadAllTextAsync(SamplePath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSampleDoesNotBecomeTheLiveConfig()
    {
        // It sits next to config.yaml and must never be mistaken for it.
        await LoadAsync("""
                        syncPaths:
                          - BepInEx/patchers
                        exclusions: []
                        """);

        NarcoNetConfig config = await LoadAsync();

        Assert.Contains(config.SyncPaths, sp => sp.Path == "BepInEx/patchers");
        Assert.DoesNotContain(config.SyncPaths, sp => sp.Path == "BepInEx/plugins");
    }

    /// <summary>
    ///     It lives in the mod folder, which an admin may well sync. Rewritten every start and
    ///     changing with every release, and there is nothing a client can do with it.
    /// </summary>
    [Fact]
    public async Task TheSampleIsNotServedToClients()
    {
        NarcoNetConfig config = await LoadAsync("""
                                                syncPaths:
                                                  - SPT_Runtime/user/mods
                                                exclusions: []
                                                """);

        Assert.Contains(
            config.Exclusions,
            e => Glob.CreateNoEnd(e).IsMatch("SPT_Runtime/user/mods/NarcoNet-Server/config.yaml.sample"));
    }

    [Fact]
    public async Task The_Examples_Work_When_Uncommented()
    {
        await LoadAsync();
        string sample = await File.ReadAllTextAsync(SamplePath);

        foreach (string start in (string[])["# firstTime:", "  # admin:"])
        {
            sample = Uncomment(sample, start);
        }

        NarcoNetConfig config = await LoadAsync(sample);

        Assert.Equal(
            [new FirstTimeRule("BepInEx/config/SAIN.cfg"), new FirstTimeRule("BepInEx/config/SomeMod", 2)],
            config.FirstTime);

        ProfileOverride admin = config.Profiles["admin"];
        Assert.True(admin.FikaAdmins);
        Assert.Equal(["66f0123456789abcdef01234"], admin.Members);
        Assert.Equal(["BepInEx/plugins/AdminTool"], admin.Only);
        Assert.Equal(["headless", "admin"], config.ProfileOrder);
    }

    /// <summary>The settings have a sample too, but never a file that the owner did not make.</summary>
    [Fact]
    public async Task The_Settings_Example_Is_Written_And_Not_Served()
    {
        NarcoNetConfig config = await LoadAsync("""
                                                syncPaths:
                                                  - SPT_Runtime/user/mods
                                                exclusions: []
                                                """);

        Assert.True(File.Exists(Path.Combine(ModDir, "settings.yaml.sample")));
        Assert.False(File.Exists(Path.Combine(ModDir, "settings.yaml")));
        Assert.Contains(
            config.Exclusions,
            e => Glob.CreateNoEnd(e).IsMatch("SPT_Runtime/user/mods/NarcoNet-Server/settings.yaml.sample"));
    }

    [Fact]
    public async Task The_Settings_Example_Works_When_Uncommented()
    {
        await LoadAsync();
        string sample = await File.ReadAllTextAsync(Path.Combine(ModDir, "settings.yaml.sample"));
        Assert.Empty(SettingsReader.Read(sample, ["admin"]).Parts);

        SettingsConfig settings = SettingsReader.Read(
            Uncomment(Uncomment(sample, "# everyone:"), "# admin:"), ["admin"]);

        Assert.Empty(settings.UnknownGroups);
        SettingRules everyone = settings.For(null);
        Assert.Equal(
            [
                ("Show Boss Markers", "false", SettingRuleKind.Locked, 1, MenuChoice.Greyed),
                ("Marker Scale", "1.2", SettingRuleKind.Start, 1, MenuChoice.Shown),
                ("Mini-map position", "TopRight", SettingRuleKind.Start, 2, MenuChoice.Shown),
            ],
            everyone.Settings.Select(rule => (rule.Key, rule.Value, rule.Rule, rule.Round, rule.Menu)));
        Assert.Equal([new FileMenuRule("some.mod.cfg", MenuChoice.Hidden)], everyone.Files);

        SettingRules admin = settings.For("admin");
        Assert.Equal(["Marker Scale", "Mini-map position"], admin.Settings.Select(rule => rule.Key));
        Assert.Equal([new FileMenuRule("some.mod.cfg", MenuChoice.Shown)], admin.Files);
    }

    /// <summary>Take the comment marks off one example, from its first line to the first that is not a comment.</summary>
    private static string Uncomment(string yaml, string start)
    {
        List<string> lines = [.. yaml.ReplaceLineEndings("\n").Split('\n')];
        int first = lines.FindIndex(line => line.StartsWith(start, StringComparison.Ordinal));
        Assert.True(first >= 0, $"The sample has no '{start}' example.");

        for (int i = first; i < lines.Count && lines[i].TrimStart().StartsWith("# ", StringComparison.Ordinal); i++)
        {
            int mark = lines[i].IndexOf('#');
            lines[i] = lines[i].Remove(mark, 2);
        }

        return string.Join('\n', lines);
    }

    [Fact]
    public async Task TheSampleIsStillValidConfig()
    {
        // The header is comments, so an admin can copy the whole thing over their config.yaml.
        await LoadAsync();

        string sample = await File.ReadAllTextAsync(SamplePath);
        await File.WriteAllTextAsync(ConfigPath, sample);

        NarcoNetConfig config = await new ConfigService(NullLogger<ConfigService>.Instance, TestPaths.Stock(_root))
            .LoadConfigAsync(ModDir);

        Assert.NotEmpty(config.SyncPaths);
    }
}
