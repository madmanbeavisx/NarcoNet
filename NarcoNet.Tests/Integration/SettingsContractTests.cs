using NarcoNet.Server.Generated;
using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Tests.Services;
using NarcoNet.Utilities;
using NarcoNet.Utilities.Settings;

namespace NarcoNet.Tests.Integration;

/// <summary>What the server tells each player about settings, and what it then no longer compares.</summary>
public sealed class SettingsContractTests : IDisposable
{
    private const string Admin = "aaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Player = "bbbbbbbbbbbbbbbbbbbbbbbb";
    private const string Stranger = "cccccccccccccccccccccccc";
    private const string Config = "BepInEx/config";

    private const string Yaml = """
        everyone:
          maps.cfg: { Map: { Bosses: { value: false, rule: locked } } }
          menu.cfg: { f12: hidden }
        admin:
          maps.cfg: { Map: { Bosses: { value: true, rule: start } } }
          secret.cfg: { Hush: { Door: { value: Sesame, rule: locked } } }
        headless:
          maps.cfg: { Map: { Bosses: { value: host, rule: locked } } }
        """;

    private readonly string _root = Directory.CreateTempSubdirectory("narconet-settings").FullName;
    private readonly string _settings;
    private DateTime _time = DateTime.UtcNow.AddHours(-1);

    public SettingsContractTests()
    {
        ServerPathService paths = TestPaths.Stock(_root);
        Directory.CreateDirectory(paths.ModFolder);
        _settings = Path.Combine(paths.ModFolder, SettingsFile.FileName);

        Directory.CreateDirectory(Path.Combine(_root, Config));
        foreach (string name in new[] { "maps.cfg", "menu.cfg", "secret.cfg", "other.cfg" })
        {
            File.WriteAllText(Path.Combine(_root, Config, name), "content");
        }

        Write(Yaml);
    }

    public void Dispose() => Directory.Delete(_root, true);

    private void Write(string yaml)
    {
        File.WriteAllText(_settings, yaml);
        File.SetLastWriteTimeUtc(_settings, _time = _time.AddSeconds(5));
    }

    private TestListener Build(params string[] syncPaths) => TestListener.Build(
        paths: TestPaths.Stock(_root),
        syncPaths: [.. syncPaths.DefaultIfEmpty(Config).Select(path => new SyncPath(path))],
        profiles: new Dictionary<string, ProfileOverride>(StringComparer.OrdinalIgnoreCase)
        {
            ["headless"] = new() { ExclusionsToAdd = ["ui"] },
            ["admin"] = new() { Members = [Admin] },
        },
        players: [Admin, Player]);

    private static async Task<(string Known, SettingRules Rules)> RulesAsync(
        TestListener built, string? player, string? profile = null, string version = "99.0.0")
    {
        TestResponse response = await built.GetAsync(NarcoNetRoutes.GetSettings, player, profile, version);
        Assert.Equal(200, response.Status);
        return (response.Headers[NarcoNetHeaders.Settings], SettingRules.Read(response.Body)!);
    }

    private static string? Bosses(SettingRules rules) => rules.Settings.Single(rule => rule.File == "maps.cfg").Value;

    [Fact]
    public async Task Each_Player_Gets_Their_Own_Rules()
    {
        TestListener built = Build();

        (string known, SettingRules player) = await RulesAsync(built, Player);
        Assert.Equal("known", known);
        Assert.Equal([new SettingRule("maps.cfg", "Map", "Bosses", "false", SettingRuleKind.Locked, 1, MenuChoice.Greyed)], player.Settings);
        Assert.Equal([new FileMenuRule("menu.cfg", MenuChoice.Hidden)], player.Files);

        (known, SettingRules admin) = await RulesAsync(built, Admin);
        Assert.Equal("known", known);
        Assert.Equal("true", Bosses(admin));
        Assert.Contains(admin.Settings, rule => rule is { File: "secret.cfg", Value: "Sesame" });
    }

    [Theory]
    [InlineData(Player, null)]
    [InlineData(null, null)]
    [InlineData(Stranger, null)]
    [InlineData(Player, "admin")]
    [InlineData(null, "admin")]
    [InlineData(Player, "headless")]
    [InlineData(Admin, "headless")]
    public async Task Nobody_Else_Sees_An_Admins_Values(string? player, string? profile)
    {
        File.Delete(Path.Combine(_root, Config, "secret.cfg"));
        TestListener built = Build();
        await built.GetAsync(NarcoNetRoutes.GetHashes, Admin);

        foreach (string route in new[]
                 {
                     NarcoNetRoutes.GetSettings, NarcoNetRoutes.GetSyncPaths, NarcoNetRoutes.GetExclusions,
                     NarcoNetRoutes.GetHashes, NarcoNetRoutes.GetMods,
                 })
        {
            string body = (await built.GetAsync(route, player, profile)).Body;
            Assert.All(new[] { "secret", "Hush", "Door", "Sesame" }, word => Assert.DoesNotContain(word, body));
        }
    }

    private static async Task AssertIsToldToKeepAsync(TestListener built, string? player, string version = "99.0.0")
    {
        (string known, SettingRules rules) = await RulesAsync(built, player, version: version);
        Assert.Equal("unknown", known);
        Assert.Empty(rules.Settings);
        Assert.Empty(rules.Files);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Stranger)]
    public async Task An_Unknown_Player_Is_Told_To_Keep_What_They_Have(string? player) =>
        await AssertIsToldToKeepAsync(Build(), player);

    [Fact]
    public async Task A_Client_That_Is_Too_Old_Too() => await AssertIsToldToKeepAsync(Build(), Player, "1.9.0");

    [Fact]
    public async Task So_Is_Everyone_While_The_File_Was_Never_Readable()
    {
        Write("everyone: {");
        TestListener built = Build();
        await AssertIsToldToKeepAsync(built, Player);

        // Nobody knows which of these files have rules, so none is compared until it is corrected.
        Assert.DoesNotContain(".cfg", (await built.GetAsync(NarcoNetRoutes.GetHashes, Player)).Body);
        Assert.Contains(Config, (await built.GetAsync(NarcoNetRoutes.GetExclusions, Player)).Body);
    }

    [Fact]
    public async Task Without_The_File_The_Player_Has_No_Rules()
    {
        File.Delete(_settings);
        TestListener built = Build();
        (string known, SettingRules rules) = await RulesAsync(built, Player);
        Assert.Equal("known", known);
        Assert.Empty(rules.Settings);
        Assert.Contains("maps.cfg", (await built.GetAsync(NarcoNetRoutes.GetHashes, Player)).Body);
        Assert.Equal("[]", (await built.GetAsync(NarcoNetRoutes.GetExclusions, Player)).Body);
    }

    [Fact]
    public async Task A_Headless_Gets_The_Rules_Of_Headless()
    {
        (_, SettingRules rules) = await RulesAsync(Build(), Player, "headless");
        Assert.Equal("host", Bosses(rules));
        Assert.Equal([new FileMenuRule("menu.cfg", MenuChoice.Hidden)], rules.Files);
    }

    [Theory]
    [InlineData(Config)]
    [InlineData(Config + "/maps.cfg")]
    [InlineData("bepinex/CONFIG/Maps.cfg/")]
    public async Task A_File_With_Rules_Is_Not_Compared(string syncPath)
    {
        TestListener built = Build(syncPath, Config + "/other.cfg");

        string hashes = (await built.GetAsync(NarcoNetRoutes.GetHashes, Player)).Body;
        Assert.DoesNotContain("maps.cfg", hashes, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("other.cfg", hashes);
        Assert.Contains($"{Config}/maps.cfg", (await built.GetAsync(NarcoNetRoutes.GetExclusions, Player)).Body);
        Assert.DoesNotContain("maps.cfg", (await built.GetAsync(NarcoNetRoutes.GetSyncPaths, Player)).Body, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(200, (await built.GetAsync(NarcoNetRoutes.FetchFile + Config + "/maps.cfg", Player)).Status);
    }

    [Fact]
    public async Task A_File_That_Only_Has_A_Menu_Choice_Is_Still_Compared()
    {
        TestListener built = Build();
        Assert.Contains("menu.cfg", (await built.GetAsync(NarcoNetRoutes.GetHashes, Player)).Body);
        Assert.DoesNotContain("menu.cfg", (await built.GetAsync(NarcoNetRoutes.GetExclusions, Player)).Body);
    }

    [Fact]
    public async Task A_Change_Counts_Without_A_Restart()
    {
        TestListener built = Build();
        Assert.Contains("other.cfg", (await built.GetAsync(NarcoNetRoutes.GetHashes, Player)).Body);

        Write(Yaml.Replace("menu.cfg: { f12: hidden }", "other.cfg: { S: { K: { value: 1, rule: start } } }"));

        Assert.DoesNotContain("other.cfg", (await built.GetAsync(NarcoNetRoutes.GetHashes, Player)).Body);
        Assert.Contains((await RulesAsync(built, Player)).Rules.Settings, rule => rule.File == "other.cfg");
    }
}
