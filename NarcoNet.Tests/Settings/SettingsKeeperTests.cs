using BepInEx.Configuration;

using NarcoNet.Settings;
using NarcoNet.Utilities.Settings;

namespace NarcoNet.Tests.Settings;

/// <summary>The server's settings in the running game, with real BepInEx settings files.</summary>
public sealed class SettingsKeeperTests : IDisposable
{
    private const string Server = "11111111-1111-1111-1111-111111111111";
    private const string Player = "66f0123456789abcdef01234";
    private const string Address = "https://127.0.0.1:6969";

    private readonly string _root = Directory.CreateTempSubdirectory("narconet-keeper").FullName;
    private readonly List<string> _log = [];
    private readonly ConfigFile _config;
    private readonly List<ModSettings> _mods = [];
    private readonly SettingsKeeper _keeper;

    public SettingsKeeperTests()
    {
        Directory.CreateDirectory(PathOf(""));
        _config = new ConfigFile(PathOf("mod.cfg"), saveOnInit: false);
        _mods.Add(new ModSettings("Mod", "mod.cfg", _config));
        _keeper = Keeper();
    }

    public void Dispose() => Directory.Delete(_root, true);

    private string PathOf(string file) => Path.Combine(_root, "BepInEx", "config", file);

    private SettingsKeeper Keeper() => new(_root, () => _mods, _log.Add);

    private static SettingRule Rule(string value, SettingRuleKind kind = SettingRuleKind.Locked, int round = 1,
        MenuChoice menu = MenuChoice.Shown, string key = "Size", string file = "mod.cfg") =>
        new(file, "General", key, kind == SettingRuleKind.Own ? null : value, kind, round, menu);

    private bool Take(params SettingRule[] rules) =>
        _keeper.Take(Server, Address, Player, new SettingRules(SettingRules.CurrentFormat, rules, []));

    [Fact]
    public void A_New_Locked_Value_Is_Set_And_Asks_For_A_Restart()
    {
        ConfigEntry<int> size = _config.Bind("General", "Size", 1);

        Assert.True(Take(Rule("5")));
        Assert.Equal(5, size.Value);
        Assert.Contains("Size = 5", File.ReadAllText(PathOf("mod.cfg")));
    }

    [Fact]
    public void A_New_Rule_For_The_Value_It_Has_Asks_For_Nothing()
    {
        _config.Bind("General", "Size", 5);

        Assert.False(Take(Rule("5")));
    }

    [Fact]
    public void The_Same_Rules_Again_Ask_For_Nothing()
    {
        ConfigEntry<int> size = _config.Bind("General", "Size", 1);
        Take(Rule("5"));

        Assert.False(Take(Rule("5")));
        Assert.Equal(5, size.Value);
    }

    [Fact]
    public void A_Changed_Value_Of_The_Server_Asks_Again()
    {
        ConfigEntry<int> size = _config.Bind("General", "Size", 1);
        Take(Rule("5"));

        Assert.True(Take(Rule("6")));
        Assert.Equal(6, size.Value);
    }

    [Fact]
    public void A_Players_Change_Is_Put_Back_At_Once_And_Asks_For_Nothing()
    {
        ConfigEntry<int> size = _config.Bind("General", "Size", 1);
        Take(Rule("5"));

        size.Value = 9;

        Assert.Equal(5, size.Value);
        Assert.False(Take(Rule("5")));
        Assert.Single(_log, line => line.Contains("Size"));
    }

    [Fact]
    public void A_Difference_From_Before_The_Start_Asks_For_Nothing()
    {
        ConfigEntry<int> size = _config.Bind("General", "Size", 1);
        Take(Rule("5"));

        // As after a start without the patcher: known rules, but the old value.
        _mods.Clear();
        var other = new ConfigFile(PathOf("other.cfg"), saveOnInit: false);
        _mods.Add(new ModSettings("Mod", "mod.cfg", other));
        size = other.Bind("General", "Size", 1);

        Assert.False(Keeper().Take(Server, Address, Player, new SettingRules(SettingRules.CurrentFormat, [Rule("5")], [])));
        Assert.Equal(5, size.Value);
    }

    [Fact]
    public void A_Starting_Value_Is_Set_Once_And_Stays_Changeable()
    {
        ConfigEntry<int> size = _config.Bind("General", "Size", 1);

        Assert.True(Take(Rule("5", SettingRuleKind.Start)));
        Assert.Equal(5, size.Value);

        size.Value = 9;

        Assert.False(Take(Rule("5", SettingRuleKind.Start)));
        Assert.Equal(9, size.Value);
    }

    [Fact]
    public void A_Higher_Round_Sets_It_Again()
    {
        ConfigEntry<int> size = _config.Bind("General", "Size", 1);
        Take(Rule("5", SettingRuleKind.Start));
        size.Value = 9;

        Assert.True(Take(Rule("5", SettingRuleKind.Start, round: 2)));
        Assert.Equal(5, size.Value);
    }

    [Fact]
    public void A_Starting_Value_Is_Saved_For_A_Mod_That_Does_Not_Save_By_Itself()
    {
        _config.Bind("General", "Size", 1);
        _config.SaveOnConfigSet = false;

        Take(Rule("5", SettingRuleKind.Start));

        Assert.Contains("Size = 5", File.ReadAllText(PathOf("mod.cfg")));
    }

    [Fact]
    public void No_Starting_Value_Is_Given_While_The_List_Cannot_Be_Opened()
    {
        ConfigEntry<int> size = _config.Bind("General", "Size", 1);
        Directory.CreateDirectory(Path.Combine(_root, "NarcoNet_Data"));
        string list = Path.Combine(_root, "NarcoNet_Data", ReceivedValues.FileName);

        using (new FileStream(list, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(Take(Rule("5", SettingRuleKind.Start)));
        }

        Assert.Equal(1, size.Value);
    }

    [Fact]
    public void A_Value_The_Mod_Writes_Differently_Is_Not_New_Each_Time()
    {
        ConfigEntry<float> size = _config.Bind("General", "Size", 2f);
        ConfigEntry<int> range = _config.Bind("General", "Range", 1,
            new ConfigDescription("", new AcceptableValueRange<int>(0, 3)));
        SettingRule[] rules = [Rule("1"), Rule("9", key: "Range")];

        Assert.True(Take(rules));
        Assert.False(Take(rules));
        Assert.Equal(1f, size.Value);
        Assert.Equal(3, range.Value);

        range.Value = 2;
        Assert.Equal(3, range.Value);
    }

    [Fact]
    public void A_Value_The_Mod_Cannot_Read_Is_Left_Out()
    {
        ConfigEntry<int> size = _config.Bind("General", "Size", 1);

        Assert.False(Take(Rule("large")));
        size.Value = 2;

        Assert.Equal(2, size.Value);
        Assert.Single(_log, line => line.Contains("Size"));
    }

    [Fact]
    public void A_Mod_That_Answers_With_Its_Own_Change_Does_Not_Loop()
    {
        ConfigEntry<int> size = _config.Bind("General", "Size", 1);
        int answers = 0;
        size.SettingChanged += (_, _) =>
        {
            if (answers++ < 2)
            {
                size.Value = 10 + answers;
            }
        };

        Take(Rule("5"));

        Assert.Equal(5, size.Value);
    }

    [Fact]
    public void A_Mod_That_Insists_On_Its_Own_Value_Does_Not_Hang_The_Game()
    {
        ConfigEntry<int> size = _config.Bind("General", "Size", 1);
        size.SettingChanged += (_, _) => size.Value = 7;

        Take(Rule("5"));
        size.Value = 3;

        Assert.Equal(7, size.Value);
    }

    [Fact]
    public void A_Setting_Of_A_Mod_That_Is_Not_Loaded_Goes_Into_Its_File()
    {
        File.WriteAllText(PathOf("other.cfg"), "[General]\n\nSize = 1\n");

        Assert.True(Take(Rule("5", file: "other.cfg")));
        Assert.Contains("Size = 5", File.ReadAllText(PathOf("other.cfg")));
        Assert.False(Take(Rule("5", file: "other.cfg")));
    }

    [Fact]
    public void A_Rule_That_Is_Gone_Frees_The_Setting()
    {
        ConfigEntry<int> size = _config.Bind("General", "Size", 1);
        Take(Rule("5"));

        Assert.False(Take());
        Assert.Equal(5, size.Value);

        size.Value = 9;
        Assert.Equal(9, size.Value);
    }

    [Fact]
    public void A_Menu_Change_Asks_For_Nothing()
    {
        _config.Bind("General", "Size", 1);
        Take(Rule("5"));

        Assert.False(Take(Rule("5", menu: MenuChoice.Hidden)));
    }

    [Fact]
    public void A_Setting_Added_Later_Is_Locked()
    {
        Take(Rule("5"));
        ConfigEntry<int> size = _config.Bind("General", "Size", 1);

        _keeper.LookAgain();
        Assert.Equal(5, size.Value);

        size.Value = 9;
        Assert.Equal(5, size.Value);
    }

    [Fact]
    public void A_Starting_Value_Waits_For_A_Setting_That_Is_Not_There_Yet()
    {
        Take(Rule("5", SettingRuleKind.Start));
        ConfigEntry<int> size = _config.Bind("General", "Size", 1);

        Take(Rule("5", SettingRuleKind.Start));

        Assert.Equal(5, size.Value);
    }

    [Fact]
    public void The_Stored_Rules_Are_Kept_From_The_Start()
    {
        ConfigEntry<int> size = _config.Bind("General", "Size", 1);
        Take(Rule("5"));

        var next = new ConfigFile(PathOf("mod.cfg"), saveOnInit: false);
        size = next.Bind("General", "Size", 1);
        _mods[0] = new ModSettings("Mod", "mod.cfg", next);
        Keeper().Begin(Server, Player);
        size.Value = 9;

        Assert.Equal(5, size.Value);
    }

    [Fact]
    public void The_Patcher_Finds_The_Rules_Under_The_Address()
    {
        Take(Rule("5"));

        StoredRules stored = StoredRules.Load(Path.Combine(_root, "NarcoNet_Data", StoredRules.FileName), _log.Add, out _);

        Assert.Equal(Server, stored.ServerAt("https://127.0.0.1:6969/"));
        Assert.NotNull(stored.Of(Server, Player));
    }

    [Fact]
    public void Rules_That_Cannot_Be_Stored_Never_Ask_For_A_Restart()
    {
        ConfigEntry<int> size = _config.Bind("General", "Size", 1);
        // A folder with the file's name, so it cannot be written.
        Directory.CreateDirectory(Path.Combine(_root, "NarcoNet_Data", StoredRules.FileName, "x"));

        Assert.False(Take(Rule("5")));
        Assert.Equal(5, size.Value);
    }
}
