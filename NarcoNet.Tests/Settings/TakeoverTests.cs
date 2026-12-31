using System.Text.Json;

using BepInEx.Configuration;

using NarcoNet.Settings;
using NarcoNet.Utilities;
using NarcoNet.Utilities.Settings;

namespace NarcoNet.Tests.Settings;

/// <summary>Players who had their settings from SPT Server Manager's own plugin before.</summary>
public sealed class TakeoverTests : IDisposable
{
    private const string Server = "aaaaaaaa-1111-1111-1111-111111111111";
    private const string Address = "https://1.2.3.4:6969";
    private const string Player = "0123456789abcdef01234567";
    private const string Manager = "0123456789abcdef0123456789abcdef";
    private const string OtherManager = "ffffffffffffffffffffffffffffffff";
    private const string OldList = "ServerSettings.received.json";

    private readonly string _root = Directory.CreateTempSubdirectory("narconet-takeover").FullName;
    private readonly List<string> _log = [];

    public TakeoverTests()
    {
        Directory.CreateDirectory(Cfg(""));
        File.WriteAllText(Cfg("maps.cfg"), "[Map]\nZoom = 9\n");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Cfg(string name) => Path.Combine(_root, "BepInEx", "config", name);
    private string Data(string name) => Path.Combine(_root, NarcoNetConstants.DataDirectoryName, name);

    private static SettingRule Zoom(string value, int round) =>
        new("maps.cfg", "Map", "Zoom", value, SettingRuleKind.Start, round, MenuChoice.Shown);

    private static SettingRules From(params SettingRule[] rules) => new(SettingRules.CurrentFormat, rules, [], Manager);

    private void HadBefore(int round, string manager = Manager) =>
        File.WriteAllText(Cfg(OldList), JsonSerializer.Serialize(
            new[] { new { File = "maps.cfg", Section = "Map", Key = "Zoom", Round = round, Server = manager } }));

    private void Play(params SettingRule[] rules)
    {
        var stored = new StoredRules();
        stored.SetAddress(Address, Server);
        stored.Set(Server, Player, From(rules));
        Assert.True(stored.Save(Data(StoredRules.FileName), _log.Add));
        StartupSettings.Apply(_root, ["game.exe", $"-token={Player}", $"-config={{'BackendUrl':'{Address}'}}"], _log.Add);
    }

    private string Text => File.ReadAllText(Cfg("maps.cfg"));

    private void OldPlugin(string? manager)
    {
        foreach (string file in new[] { "plugins/ServerSettings/ServerSettings.dll", "plugins/ServerSettings/files/a.cfg", "patchers/ServerSettings/ServerSettings.Patcher.dll" })
        {
            string path = Path.Combine(_root, "BepInEx", file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "");
        }

        if (manager is not null)
        {
            File.WriteAllText(Path.Combine(_root, "BepInEx/plugins/ServerSettings/rules.json"),
                $$"""{ "Format": 1, "Settings": [], "Files": [], "Server": "{{manager}}" }""");
        }
    }

    private IReadOnlyList<string> ToRemove(Func<string, bool>? isListed = null) =>
        ServerSettingsTakeover.FilesToRemove(_root, Manager, isListed ?? (_ => false));

    [Fact]
    public void Nobody_Gets_A_Starting_Value_Twice()
    {
        HadBefore(round: 3);
        Play(Zoom("2", 3));
        Assert.Contains("Zoom = 9", Text);
        Assert.Empty(_log);
    }

    [Fact]
    public void A_Higher_Round_Still_Counts()
    {
        HadBefore(round: 3);
        Play(Zoom("2", 4));
        Assert.Contains("Zoom = 2", Text);
    }

    [Fact]
    public void Notes_Of_Another_Server_Are_Left_Out()
    {
        HadBefore(round: 3, OtherManager);
        Play(Zoom("2", 1));
        Assert.Contains("Zoom = 2", Text);
    }

    [Fact]
    public void The_Running_Game_Copies_The_Notes_Too()
    {
        HadBefore(round: 3);
        var config = new ConfigFile(Cfg("maps.cfg"), saveOnInit: false);
        ConfigEntry<int> zoom = config.Bind("Map", "Zoom", 1);
        var keeper = new SettingsKeeper(_root, () => [new ModSettings("Maps", "maps.cfg", config)], _log.Add);

        Assert.False(keeper.Take(Server, Address, Player, From(Zoom("2", 3))));
        Assert.Equal(9, zoom.Value);
    }

    [Fact]
    public void It_Happens_Once()
    {
        HadBefore(round: 1);
        Play(Zoom("2", 1));

        // Noted by a manager that is no longer in charge.
        HadBefore(round: 5);
        Play(Zoom("2", 2));

        Assert.Contains("Zoom = 2", Text);
        Assert.True(File.Exists(Cfg(OldList)));
    }

    [Fact]
    public void A_List_That_Is_In_Use_Is_Tried_Again_And_Gives_Nothing_Away()
    {
        HadBefore(round: 3);
        using (new FileStream(Cfg(OldList), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Play(Zoom("2", 4));
            Assert.Contains("Zoom = 9", Text);
            Assert.Single(_log);
        }

        Play(Zoom("2", 3));
        Assert.Contains("Zoom = 9", Text);
        Play(Zoom("2", 4));
        Assert.Contains("Zoom = 2", Text);
    }

    [Theory]
    [InlineData("{ damaged")]
    [InlineData("null")]
    [InlineData("[null, {\"File\":\"maps.cfg\"}]")]
    public void A_Damaged_List_Counts_As_Empty(string text)
    {
        File.WriteAllText(Cfg(OldList), text);
        Play(Zoom("2", 1));
        Assert.Contains("Zoom = 2", Text);
    }

    [Theory]
    [InlineData(Manager)]
    [InlineData(null)]
    public void Removes_The_Old_Plugin(string? manager)
    {
        OldPlugin(manager);
        string[] expected =
        [
            "BepInEx/patchers/ServerSettings/ServerSettings.Patcher.dll", "BepInEx/plugins/ServerSettings/ServerSettings.dll",
            "BepInEx/plugins/ServerSettings/files/a.cfg",
            .. manager is null ? Array.Empty<string>() : ["BepInEx/plugins/ServerSettings/rules.json"],
        ];
        Assert.Equal(expected, ToRemove().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Without_The_Old_Plugin_There_Is_Nothing_To_Remove() => Assert.Empty(ToRemove());

    [Fact]
    public void Leaves_It_If_It_Belongs_To_Another_Server()
    {
        OldPlugin(OtherManager);
        Assert.Empty(ToRemove());
    }

    [Fact]
    public void Leaves_It_If_Its_Rules_Cannot_Be_Read()
    {
        OldPlugin(Manager);
        File.WriteAllText(Path.Combine(_root, "BepInEx/plugins/ServerSettings/rules.json"), "{ damaged");
        Assert.Empty(ToRemove());
    }

    [Fact]
    public void Leaves_It_While_It_Is_Still_Sent()
    {
        OldPlugin(Manager);
        Assert.Empty(ToRemove(file => file.EndsWith("ServerSettings.dll")));
    }

    private const string PluginFolder = "BepInEx/plugins/ServerSettings";
    private const string PatcherFolder = "BepInEx/patchers/ServerSettings";

    /// <summary>What NarcoNet 2.2.0 left: the files are gone and the folders are not.</summary>
    private void OnlyFoldersAreLeft()
    {
        Directory.CreateDirectory(Path.Combine(_root, PluginFolder, "files"));
        Directory.CreateDirectory(Path.Combine(_root, PatcherFolder));
    }

    [Fact]
    public void Removes_The_Folders_That_Were_Left_Behind()
    {
        OnlyFoldersAreLeft();

        Assert.Equal([PluginFolder, PatcherFolder], ServerSettingsTakeover.RemoveEmptyFolders(_root, _ => false));

        Assert.False(Directory.Exists(Path.Combine(_root, PluginFolder)));
        Assert.False(Directory.Exists(Path.Combine(_root, PatcherFolder)));
        Assert.True(Directory.Exists(Path.Combine(_root, "BepInEx/plugins")));
        Assert.True(Directory.Exists(Path.Combine(_root, "BepInEx/patchers")));
        Assert.Empty(ServerSettingsTakeover.RemoveEmptyFolders(_root, _ => false));
    }

    [Fact]
    public void Leaves_A_Folder_With_A_File_In_It()
    {
        OnlyFoldersAreLeft();
        File.WriteAllText(Path.Combine(_root, PluginFolder, "files", "a.cfg"), "");

        Assert.Equal([PatcherFolder], ServerSettingsTakeover.RemoveEmptyFolders(_root, _ => false));
        Assert.True(File.Exists(Path.Combine(_root, PluginFolder, "files", "a.cfg")));
    }

    [Theory]
    [InlineData(PluginFolder)]
    [InlineData(PluginFolder + "/files")]
    public void Leaves_A_Folder_That_The_Server_Has(string listed)
    {
        // It would only be made again.
        OnlyFoldersAreLeft();

        Assert.Equal([PatcherFolder], ServerSettingsTakeover.RemoveEmptyFolders(_root, folder => folder == listed));
        Assert.True(Directory.Exists(Path.Combine(_root, PluginFolder, "files")));
    }

    [Fact]
    public void Does_Not_Work_Against_The_Old_Plugin()
    {
        OldPlugin(Manager);
        HadBefore(round: 1);
        var config = new ConfigFile(Cfg("maps.cfg"), saveOnInit: false);
        ConfigEntry<int> zoom = config.Bind("Map", "Zoom", 1);
        var keeper = new SettingsKeeper(_root, () => [new ModSettings("Maps", "maps.cfg", config)], _log.Add);
        SettingRule locked = Zoom("2", 1) with { Rule = SettingRuleKind.Locked, Menu = MenuChoice.Hidden };

        Assert.False(keeper.Take(Server, Address, Player, From(locked)));
        keeper.LookAgain();
        zoom.Value = 4;
        Assert.Equal(4, zoom.Value);
        Assert.Empty(zoom.Description.Tags);
        Assert.NotNull(StoredRules.Load(Data(StoredRules.FileName), _log.Add, out _).Of(Server, Player));

        Play(locked);
        Assert.Contains("Zoom = 4", Text);

        // It may still have given something in the meantime, which counts once it is gone.
        HadBefore(round: 2);
        Directory.Delete(Path.Combine(_root, "BepInEx/plugins/ServerSettings"), recursive: true);
        Play(Zoom("3", 2));
        Assert.Contains("Zoom = 4", Text);
        Play(locked);
        Assert.Contains("Zoom = 2", Text);
    }

    [Fact]
    public void Its_Files_Are_Taken_Out_Like_Those_Of_A_Group()
    {
        var mine = new ModFile("1");
        var local = new Dictionary<string, Dictionary<string, ModFile>>
        {
            ["BepInEx/plugins"] = new() { [@"BepInEx\plugins\ServerSettings\ServerSettings.dll"] = mine, ["BepInEx/plugins/Other.dll"] = mine },
        };

        ListingRules.TakeOut(local, "there", ["BepInEx/plugins/ServerSettings/ServerSettings.dll"]);

        Assert.Equal(["BepInEx/plugins/Other.dll"], local["BepInEx/plugins"].Keys);
        Assert.Equal(["BepInEx/plugins/ServerSettings/ServerSettings.dll"], local["there"].Keys);
    }
}
