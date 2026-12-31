using System.Text;

using NarcoNet.Utilities.Settings;

namespace NarcoNet.Tests.Settings;

/// <summary>Writing the server's values into a player's settings files.</summary>
public sealed class RuleApplierTests : IDisposable
{
    private const string Cfg = "## Made by Maps\r\n\r\n[Keys]\r\n\r\n# Setting type: KeyboardShortcut\r\nOpen = M + LeftShift\r\n\r\n[Map]\r\nBosses = true\r\nZoom = 1.5\r\n";

    private readonly string _temp = Directory.CreateTempSubdirectory("narconet-rules").FullName;
    private readonly List<string> _log = [];

    private string Config => Path.Combine(_temp, "config");

    public RuleApplierTests()
    {
        Directory.CreateDirectory(Config);
        File.WriteAllText(In("maps.cfg"), Cfg);
    }

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private string In(string name) => Path.Combine(Config, name);
    private string Text(string name = "maps.cfg") => File.ReadAllText(In(name));

    private static SettingRule Locked(string key, string value, string file = "maps.cfg") =>
        new(file, "Map", key, value, SettingRuleKind.Locked, 1, MenuChoice.Greyed);

    private static SettingRule Start(string key, string value, int round = 1) =>
        new("maps.cfg", "Map", key, value, SettingRuleKind.Start, round, MenuChoice.Shown);

    private (IReadOnlyList<SettingRule> Done, IReadOnlyList<AppliedChange> Changed) Apply(params SettingRule[] rules) =>
        new RuleApplier(Config, _log.Add).Apply(rules, _ => 0);

    [Fact]
    public void Writes_The_Values()
    {
        Apply(Locked("Bosses", "false"), Start("Zoom", "2"));
        Assert.Equal(Cfg.Replace("Bosses = true", "Bosses = false").Replace("Zoom = 1.5", "Zoom = 2"), Text());
    }

    [Fact]
    public void A_Starting_Value_The_Player_Had_Is_Not_Written()
    {
        (IReadOnlyList<SettingRule> done, _) = new RuleApplier(Config, _log.Add).Apply([Start("Zoom", "2", round: 3)], _ => 3);
        Assert.Empty(done);
        Assert.Equal(Cfg, Text());
    }

    [Fact]
    public void A_Higher_Round_Is_Written_Again()
    {
        new RuleApplier(Config, _log.Add).Apply([Start("Zoom", "2", round: 3)], _ => 2);
        Assert.Contains("Zoom = 2", Text());
    }

    [Fact]
    public void Tells_What_Changed()
    {
        File.WriteAllText(In("a.cfg"), "[Map]\nA = 1\nB = 2\n");
        SettingRule same = Locked("A", "1", "a.cfg"), other = Locked("B", "3", "a.cfg");

        (IReadOnlyList<SettingRule> done, IReadOnlyList<AppliedChange> changed) = Apply(same, other);

        Assert.Equal([same, other], done);
        Assert.Equal([new AppliedChange(other)], changed);
    }

    [Fact]
    public void A_Setting_That_Was_Not_There_Is_No_Change()
    {
        (IReadOnlyList<SettingRule> done, IReadOnlyList<AppliedChange> changed) = Apply(Locked("New", "1"), Locked("A", "1", "new.cfg"));
        Assert.Equal(2, done.Count);
        Assert.Empty(changed);
        Assert.Contains("New = 1", Text());
    }

    [Fact]
    public void A_Rule_Without_A_Value_Writes_Nothing()
    {
        Apply(new SettingRule("new.cfg", "Map", "A", null, SettingRuleKind.Own, 1, MenuChoice.Hidden));
        Assert.False(File.Exists(In("new.cfg")));
        Assert.Empty(_log);
    }

    [Fact]
    public void Other_Settings_Stay_Byte_For_Byte()
    {
        byte[] mark = [0xEF, 0xBB, 0xBF];
        File.WriteAllBytes(In("maps.cfg"), [.. mark, .. Encoding.UTF8.GetBytes(Cfg)]);
        Apply(Locked("Bosses", "false"));
        Assert.Equal([.. mark, .. Encoding.UTF8.GetBytes(Cfg.Replace("Bosses = true", "Bosses = false"))], File.ReadAllBytes(In("maps.cfg")));
    }

    [Fact]
    public void A_File_That_Is_Right_Already_Is_Not_Written()
    {
        DateTime before = DateTime.UtcNow.AddDays(-1);
        File.SetLastWriteTimeUtc(In("maps.cfg"), before);
        Apply(Locked("Bosses", "true"));
        Assert.Equal(before, File.GetLastWriteTimeUtc(In("maps.cfg")));
    }

    [Fact]
    public void A_Missing_Cfg_Is_Made()
    {
        Apply(Locked("Bosses", "false", "Folder/new.cfg"));
        Assert.Equal(("Map", "Bosses", "false"),
            new CfgText(Text("Folder/new.cfg")).Entries.Select(e => (e.Section, e.Key, e.Value)).Single());
        Assert.Equal(["new.cfg"], Directory.GetFileSystemEntries(In("Folder")).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData("../x.cfg")]
    [InlineData("a/../../x.cfg")]
    [InlineData("C:/x.cfg")]
    [InlineData("/x.cfg")]
    [InlineData("..\\x.cfg")]
    [InlineData("")]
    public void Refuses_To_Leave_The_Folder(string path)
    {
        (IReadOnlyList<SettingRule> done, _) = Apply(Locked("Bosses", "false", path), Locked("Zoom", "2"));

        Assert.False(File.Exists(Path.Combine(_temp, "x.cfg")));
        Assert.Equal(["maps.cfg"], Directory.GetFileSystemEntries(Config).Select(Path.GetFileName));
        Assert.Contains("Zoom = 2", Text());
        Assert.Contains(path, Assert.Single(_log));
        Assert.Single(done);
    }

    [Fact]
    public void A_File_In_Use_Is_Left_Alone_And_The_Others_Are_Done()
    {
        File.WriteAllText(In("a.cfg"), "[Map]\nBosses = true\n");
        IReadOnlyList<SettingRule> done;
        using (new FileStream(In("a.cfg"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            done = Apply(Locked("Bosses", "false", "a.cfg"), Locked("Bosses", "false")).Done;
        }

        Assert.Equal("maps.cfg", Assert.Single(done).File);
        Assert.Equal("[Map]\nBosses = true\n", Text("a.cfg"));
        Assert.Contains("Bosses = false", Text());
        Assert.Contains("a.cfg", Assert.Single(_log));
    }

    [Fact]
    public void A_File_That_Is_No_Text_Is_Left_Alone()
    {
        byte[] damaged = [0xFF, 0xFE, 0x00, 0x80];
        File.WriteAllBytes(In("maps.cfg"), damaged);
        Assert.Empty(Apply(Locked("Bosses", "false")).Done);
        Assert.Equal(damaged, File.ReadAllBytes(In("maps.cfg")));
        Assert.Contains("maps.cfg", Assert.Single(_log));
    }

    [Theory]
    [InlineData("Map", "Bob's")]
    [InlineData("Map", "Size [m]")]
    [InlineData("it's", "Zoom")]
    [InlineData(" Map ", "Zoom")]
    public void A_Name_That_BepInEx_Refuses_Is_Never_Written(string section, string key)
    {
        // BepInEx would throw on such a file, and the mod would not load.
        Apply(new SettingRule("maps.cfg", section, key, "1", SettingRuleKind.Locked, 1, MenuChoice.Greyed), Locked("Bosses", "false"));
        Assert.Equal(Cfg.Replace("Bosses = true", "Bosses = false"), Text());
        Assert.Contains(key, Assert.Single(_log));
    }

    [Fact]
    public void Rules_Survive_Being_Written_And_Read()
    {
        var rules = new SettingRules(SettingRules.CurrentFormat,
            [Locked("Bosses", "false"), new SettingRule("a.cfg", "S", "K", null, SettingRuleKind.Own, 1, MenuChoice.Hidden)],
            [new FileMenuRule("b.cfg", MenuChoice.Hidden)], "0123456789abcdef0123456789abcdef");

        string text = rules.Write();
        SettingRules read = SettingRules.Read(text)!;

        Assert.Equal(rules.Settings, read.Settings);
        Assert.Equal(rules.Files, read.Files);
        Assert.Equal(rules.TakesOver, read.TakesOver);
        Assert.Contains("\"rule\":\"locked\"", text);
        Assert.Contains("\"menu\":\"greyed\"", text);
    }

    [Theory]
    [InlineData("{ damaged")]
    [InlineData("null")]
    [InlineData("{\"format\":2,\"settings\":[],\"files\":[]}")]
    [InlineData("{\"format\":1}")]
    [InlineData("{\"format\":1,\"settings\":[null],\"files\":[]}")]
    [InlineData("{\"format\":1,\"settings\":[],\"files\":[{}]}")]
    [InlineData("{\"format\":1,\"settings\":[{\"file\":\"a.cfg\",\"section\":\"S\",\"key\":\"K\",\"rule\":\"locked\"}],\"files\":[]}")]
    [InlineData("{\"format\":1,\"settings\":[{\"file\":\"a.cfg\",\"section\":\"S\",\"key\":\"K\",\"value\":\"1\",\"rule\":\"other\"}],\"files\":[]}")]
    public void Damaged_Rules_Are_No_Rules(string text) => Assert.Null(SettingRules.Read(text));
}
