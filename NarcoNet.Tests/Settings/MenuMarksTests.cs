using BepInEx.Configuration;

using NarcoNet.Settings;
using NarcoNet.Utilities.Settings;

namespace NarcoNet.Tests.Settings;

/// <summary>What the Configuration Manager finds on a setting that the server decides about.</summary>
public sealed class MenuMarksTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("narconet-marks").FullName;
    private readonly List<string> _log = [];
    private readonly ConfigFile _config;
    private readonly ModSettings _mod;
    private readonly MenuMarks _marks;

    public MenuMarksTests()
    {
        _config = new ConfigFile(Path.Combine(_folder, "mod.cfg"), saveOnInit: false);
        _mod = new ModSettings("Mod", "mod.cfg", _config);
        _marks = new MenuMarks(_ => { }, _log.Add);
    }

    public void Dispose() => Directory.Delete(_folder, true);

    private static SettingRule Rule(string key, MenuChoice menu) =>
        new("mod.cfg", "General", key, null, SettingRuleKind.Own, 1, menu);

    private static bool IsHidden(ConfigEntryBase setting) => setting.Description.Tags.Contains("Hidden");

    private static bool IsGreyed(ConfigEntryBase setting) =>
        setting.Description.Tags.LastOrDefault() is ConfigurationManagerAttributes { ReadOnly: true, HideDefaultButton: true, CustomDrawer: not null };

    [Fact]
    public void Hides_One_Setting()
    {
        ConfigEntry<int> hidden = _config.Bind("General", "Hidden", 1, "Text");
        ConfigEntry<int> other = _config.Bind("General", "Other", 1, "Text");

        _marks.Use(_mod, [Rule("Hidden", MenuChoice.Hidden)], MenuChoice.Shown);

        Assert.True(IsHidden(hidden));
        Assert.Empty(other.Description.Tags);
    }

    [Fact]
    public void Hides_A_Whole_Mod_Except_What_Has_Its_Own_Choice()
    {
        ConfigEntry<int> one = _config.Bind("General", "One", 1);
        ConfigEntry<int> two = _config.Bind("General", "Two", 1);
        ConfigEntry<int> three = _config.Bind("General", "Three", 1);

        _marks.Use(_mod, [Rule("Two", MenuChoice.Shown), Rule("Three", MenuChoice.Greyed)], MenuChoice.Hidden);

        Assert.True(IsHidden(one));
        Assert.False(IsHidden(two) || IsGreyed(two));
        Assert.True(IsGreyed(three));
    }

    [Fact]
    public void Greys_A_Setting()
    {
        ConfigEntry<int> size = _config.Bind("General", "Size", 1, "Text");

        _marks.Use(_mod, [Rule("Size", MenuChoice.Greyed)], MenuChoice.Shown);

        Assert.True(IsGreyed(size));
    }

    [Fact]
    public void Keeps_The_Mods_Text_Limits_And_Tags()
    {
        var limits = new AcceptableValueRange<int>(0, 5);
        ConfigEntry<int> size = _config.Bind("General", "Size", 1, new ConfigDescription("Text", limits, "Advanced"));

        _marks.Use(_mod, [Rule("Size", MenuChoice.Greyed)], MenuChoice.Shown);

        Assert.Equal("Text", size.Description.Description);
        Assert.Same(limits, size.Description.AcceptableValues);
        Assert.Equal("Advanced", size.Description.Tags[0]);
        Assert.Equal(2, size.Description.Tags.Length);
    }

    [Fact]
    public void Does_Not_Touch_Settings_That_Share_The_Empty_Description()
    {
        ConfigEntry<int> hidden = _config.Bind("General", "Hidden", 1);
        ConfigEntry<int> other = _config.Bind("General", "Other", 1);

        _marks.Use(_mod, [Rule("Hidden", MenuChoice.Hidden)], MenuChoice.Shown);

        Assert.True(IsHidden(hidden));
        Assert.Empty(other.Description.Tags);
        Assert.Empty(ConfigDescription.Empty.Tags);
    }

    [Fact]
    public void Shown_Puts_The_Old_Description_Back()
    {
        ConfigEntry<int> size = _config.Bind("General", "Size", 1, "Text");
        ConfigDescription old = size.Description;

        _marks.Use(_mod, [Rule("Size", MenuChoice.Hidden)], MenuChoice.Shown);
        _marks.Use(_mod, [Rule("Size", MenuChoice.Greyed)], MenuChoice.Shown);
        Assert.False(IsHidden(size));
        _marks.Use(_mod, [], MenuChoice.Shown);

        Assert.Same(old, size.Description);
    }

    [Fact]
    public void Marking_Twice_Adds_One_Mark()
    {
        ConfigEntry<int> size = _config.Bind("General", "Size", 1);

        _marks.Use(_mod, [Rule("Size", MenuChoice.Hidden)], MenuChoice.Shown);
        _marks.Use(_mod, [Rule("Size", MenuChoice.Hidden)], MenuChoice.Shown);

        Assert.Equal(["Hidden"], size.Description.Tags);
    }

    [Fact]
    public void The_Keeper_Marks_Greyed_And_Hidden_Settings()
    {
        ConfigEntry<int> size = _config.Bind("General", "Size", 1);
        ConfigEntry<int> other = _config.Bind("General", "Other", 1);
        SettingsKeeper keeper = Keeper();

        Take(keeper, new SettingRule("mod.cfg", "General", "Size", "5", SettingRuleKind.Locked, 1, MenuChoice.Greyed));
        ConfigEntry<int> later = _config.Bind("General", "Later", 1);
        Assert.False(IsHidden(later));
        keeper.LookAgain();

        Assert.True(IsGreyed(size));
        Assert.True(IsHidden(other));
        Assert.True(IsHidden(later));

        keeper.Take("11111111-1111-1111-1111-111111111111", "https://127.0.0.1:6969", "66f0123456789abcdef01234", SettingRules.Empty);
        Assert.False(IsGreyed(size) || IsHidden(other) || IsHidden(later));
    }

    [Fact]
    public void NarcoNets_Own_Settings_Are_Never_Marked()
    {
        ConfigEntry<int> size = _config.Bind("General", "Size", 1);
        SettingsKeeper keeper = Keeper("com.madmanbeavis.narconet.cfg");

        Take(keeper);

        Assert.False(IsHidden(size));
    }

    private SettingsKeeper Keeper(string file = "mod.cfg") => new(_folder, () => [new ModSettings("Mod", file, _config)], _log.Add);

    private static void Take(SettingsKeeper keeper, params SettingRule[] rules) =>
        keeper.Take("11111111-1111-1111-1111-111111111111", "https://127.0.0.1:6969", "66f0123456789abcdef01234",
            new SettingRules(SettingRules.CurrentFormat, rules,
                [new("mod.cfg", MenuChoice.Hidden), new("com.madmanbeavis.narconet.cfg", MenuChoice.Hidden)]));
}
