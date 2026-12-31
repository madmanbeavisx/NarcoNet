using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities.Settings;

namespace NarcoNet.Tests.Services;

/// <summary>What settings.yaml says, and what comes out of it for one player.</summary>
public class SettingsReaderTests
{
    private const string Maps = "com.mpstark.dynamicmaps.cfg";
    private const string Markers = "2. Dynamic Markers";

    private const string Example = """
        everyone:
          com.mpstark.dynamicmaps.cfg:
            "2. Dynamic Markers":
              Show Boss Markers: { value: false, rule: locked }
              Icon size:         { value: 1.2,   rule: start }
          some.mod.cfg: { f12: hidden }     # the whole mod

        admin:                              # only the differences
          com.mpstark.dynamicmaps.cfg:
            "2. Dynamic Markers":
              Show Boss Markers: { value: true, rule: start }
          some.mod.cfg: { f12: shown }
        """;

    private static SettingsConfig Read(string yaml) => SettingsReader.Read(yaml, ["admin", "headless"]);

    /// <summary>The rules for an admin when the setting K in a.cfg says this for everyone and for the group.</summary>
    private static SettingRules Merged(string everyone, string admin) =>
        Read($"everyone:\n  a.cfg: {everyone}\nadmin:\n  a.cfg: {admin}\n").For("admin");

    private static SettingRule? Setting(SettingRules rules) => rules.Settings.SingleOrDefault(rule => rule.Key == "K");

    [Fact]
    public void Reads_The_Example_Of_The_Design()
    {
        SettingsConfig config = Read(Example);

        SettingRules everyone = config.For(null);
        Assert.Equal(
        [
            new SettingRule(Maps, Markers, "Show Boss Markers", "false", SettingRuleKind.Locked, 1, MenuChoice.Greyed),
            new SettingRule(Maps, Markers, "Icon size", "1.2", SettingRuleKind.Start, 1, MenuChoice.Shown),
        ], everyone.Settings);
        Assert.Equal([new FileMenuRule("some.mod.cfg", MenuChoice.Hidden)], everyone.Files);

        SettingRules admin = config.For("admin");
        Assert.Equal(
        [
            new SettingRule(Maps, Markers, "Show Boss Markers", "true", SettingRuleKind.Start, 1, MenuChoice.Shown),
            new SettingRule(Maps, Markers, "Icon size", "1.2", SettingRuleKind.Start, 1, MenuChoice.Shown),
        ], admin.Settings);
        Assert.Equal([new FileMenuRule("some.mod.cfg", MenuChoice.Shown)], admin.Files);
        Assert.Empty(config.UnknownGroups);
    }

    [Theory]
    [InlineData("")]
    [InlineData("# nothing yet")]
    [InlineData("everyone:")]
    [InlineData("everyone:\n  a.cfg:\nadmin:\n  a.cfg:\n    S:")]
    public void Nothing_Written_Gives_No_Rules(string yaml)
    {
        SettingRules rules = Read(yaml).For("admin");
        Assert.Empty(rules.Settings);
        Assert.Empty(rules.Files);
        Assert.Null(rules.TakesOver);
    }

    [Fact]
    public void A_Groups_Value_Rule_And_Round_Come_Together()
    {
        SettingRule? rule = Setting(Merged("{ S: { K: { value: 1, rule: start, round: 5 } } }", "{ S: { K: { value: 2, rule: start } } }"));
        Assert.Equal(("2", SettingRuleKind.Start, 1), (rule!.Value, rule.Rule, rule.Round));
    }

    [Fact]
    public void A_Groups_F12_Does_Not_Take_The_Lock_Away()
    {
        SettingRule? rule = Setting(Merged("{ S: { K: { value: 1, rule: locked } } }", "{ S: { K: { f12: shown } } }"));
        Assert.Equal(("1", SettingRuleKind.Locked, MenuChoice.Shown), (rule!.Value, rule.Rule, rule.Menu));
    }

    [Fact]
    public void A_Group_Can_Free_A_Setting()
    {
        SettingRules rules = Merged("{ S: { K: { value: 1, rule: locked } } }", "{ S: { K: { rule: own } } }");
        Assert.Empty(rules.Settings);
    }

    [Theory] // Each time everyone's and the group's choice, for the setting and for the file.
    [InlineData("{ f12: hidden, S: { K: { f12: hidden } } }", "{ f12: hidden, S: { K: { f12: greyed } } }", MenuChoice.Greyed)]
    [InlineData("{ f12: hidden, S: { K: { f12: hidden } } }", "{ f12: greyed }", MenuChoice.Greyed)]
    [InlineData("{ f12: hidden, S: { K: { f12: greyed } } }", "{ }", MenuChoice.Greyed)]
    [InlineData("{ f12: hidden, S: { K: { value: 1, rule: start } } }", "{ }", MenuChoice.Hidden)]
    [InlineData("{ f12: hidden, S: { K: { value: 1, rule: locked } } }", "{ f12: shown }", MenuChoice.Greyed)]
    [InlineData("{ f12: hidden, S: { K: { value: 1, rule: locked, f12: shown } } }", "{ }", MenuChoice.Shown)]
    [InlineData("{ S: { K: { value: 1, rule: start, f12: hidden } } }", "{ f12: shown }", MenuChoice.Shown)]
    public void The_Nearest_Menu_Choice_Counts(string everyone, string admin, MenuChoice expected) =>
        Assert.Equal(expected, Setting(Merged(everyone, admin))!.Menu);

    [Fact]
    public void A_Setting_Can_Be_Shown_In_A_Hidden_File()
    {
        SettingRules rules = Merged("{ f12: hidden }", "{ S: { K: { f12: shown } } }");
        Assert.Equal(new SettingRule("a.cfg", "S", "K", null, SettingRuleKind.Own, 1, MenuChoice.Shown), Setting(rules));
        Assert.Equal([new FileMenuRule("a.cfg", MenuChoice.Hidden)], rules.Files);
    }

    [Fact]
    public void A_Section_May_Be_Called_F12()
    {
        SettingRules rules = Merged("{ f12: { K: { value: 1, rule: locked } } }", "{ }");
        Assert.Equal("f12", Setting(rules)!.Section);
        Assert.Empty(rules.Files);
    }

    [Fact]
    public void Two_Spellings_Of_A_File_Are_One()
    {
        SettingRules rules = Read("everyone:\n  A.cfg: { S: { K: { value: 1, rule: locked } } }\nadmin:\n  a.CFG: { S: { K: { rule: own } } }").For("ADMIN");
        Assert.Empty(rules.Settings);
    }

    [Fact]
    public void Nobody_Gets_The_Rules_Of_Another_Group()
    {
        SettingsConfig config = Read("admin:\n  secret.cfg: { f12: hidden, S: { K: { value: 1, rule: locked } } }");
        Assert.All(new[] { null, "headless" }, profile => Assert.DoesNotContain("secret", config.For(profile).Write()));
        Assert.Contains("secret", config.For("admin").Write());
    }

    [Theory]
    [InlineData("1.20", "1.20")]
    [InlineData("true", "true")]
    [InlineData("0x10", "0x10")]
    [InlineData("\"on\"", "on")]
    [InlineData("\"\"", "")]
    [InlineData("''", "")]
    [InlineData("F5 + LeftShift", "F5 + LeftShift")]
    [InlineData("ü=#", "ü=#")]
    [InlineData("\"null\"", "null")]
    public void Keeps_Values_As_Written(string written, string expected) =>
        Assert.Equal(expected, Setting(Merged($"{{ S: {{ K: {{ value: {written}, rule: start }} }} }}", "{ }"))!.Value);

    [Fact]
    public void A_File_With_Only_TakesOver_Is_Fine()
    {
        SettingRules rules = Read("takesOver: 0123456789abcdef0123456789abcdef\n").For(null);
        Assert.Equal("0123456789abcdef0123456789abcdef", rules.TakesOver);
        Assert.Empty(rules.Settings);
    }

    [Fact]
    public void Reads_What_The_Manager_Writes()
    {
        // Exact format emitted by SPT Server Manager's NarcoNetRules.Of(...)
        const string managerYaml = """
            # Made by SPT Server Manager on its page "Client mods". Change it there, not here.
            takesOver: "0123456789abcdef0123456789abcdef"
            everyone:
              "com.mpstark.dynamicmaps.cfg":
                f12: hidden
                "2. Dynamic Markers":
                  "Show Boss Markers": { value: "false", rule: locked }
                  "Icon size": { value: "1.20", rule: start, round: 3, f12: shown }
                  "Custom label": { value: "a \"b\" \\ c", rule: locked, f12: greyed }
                  "Empty": { value: "", rule: start, round: 1 }
              "some.mod.cfg": { f12: hidden }
            admin:
              "com.mpstark.dynamicmaps.cfg":
                f12: shown
                "2. Dynamic Markers":
                  "Show Boss Markers": { rule: own, f12: shown }
                  "Icon size": { value: "2.0", rule: start, round: 4 }
              "some.mod.cfg": { f12: shown }
            """;

        SettingsConfig config = Read(managerYaml);
        Assert.Empty(config.UnknownGroups);

        SettingRules everyone = config.For(null);
        Assert.Equal("0123456789abcdef0123456789abcdef", everyone.TakesOver);
        Assert.Equal(
        [
            new SettingRule(Maps, Markers, "Show Boss Markers", "false", SettingRuleKind.Locked, 1, MenuChoice.Hidden),
            new SettingRule(Maps, Markers, "Icon size", "1.20", SettingRuleKind.Start, 3, MenuChoice.Shown),
            new SettingRule(Maps, Markers, "Custom label", "a \"b\" \\ c", SettingRuleKind.Locked, 1, MenuChoice.Greyed),
            new SettingRule(Maps, Markers, "Empty", "", SettingRuleKind.Start, 1, MenuChoice.Hidden),
        ], everyone.Settings);
        Assert.Equal(
        [
            new FileMenuRule(Maps, MenuChoice.Hidden),
            new FileMenuRule("some.mod.cfg", MenuChoice.Hidden),
        ], everyone.Files);

        SettingRules admin = config.For("admin");
        Assert.Equal("0123456789abcdef0123456789abcdef", admin.TakesOver);
        Assert.Equal(
        [
            new SettingRule(Maps, Markers, "Show Boss Markers", null, SettingRuleKind.Own, 1, MenuChoice.Shown),
            new SettingRule(Maps, Markers, "Icon size", "2.0", SettingRuleKind.Start, 4, MenuChoice.Shown),
            new SettingRule(Maps, Markers, "Custom label", "a \"b\" \\ c", SettingRuleKind.Locked, 1, MenuChoice.Greyed),
            new SettingRule(Maps, Markers, "Empty", "", SettingRuleKind.Start, 1, MenuChoice.Shown),
        ], admin.Settings);
        Assert.Equal(
        [
            new FileMenuRule(Maps, MenuChoice.Shown),
            new FileMenuRule("some.mod.cfg", MenuChoice.Shown),
        ], admin.Files);

        // Exact format emitted by NarcoNetRules.Nothing(managerId)
        const string nothingYaml = """
            # Made by SPT Server Manager on its page "Client mods". Change it there, not here.
            takesOver: "0123456789abcdef0123456789abcdef"
            """;

        SettingRules nothing = Read(nothingYaml).For(null);
        Assert.Equal("0123456789abcdef0123456789abcdef", nothing.TakesOver);
        Assert.Empty(nothing.Settings);
        Assert.Empty(nothing.Files);
    }

    [Fact]
    public void An_Unknown_Group_Is_Left_Out_And_Named()
    {
        SettingsConfig config = Read(Example + "\ntesters:\n  a.cfg: { S: { K: { value: 1, rule: locked } } }\n");
        Assert.Equal(["testers"], config.UnknownGroups);
        Assert.Equal(2, config.For("testers").Settings.Count);
        Assert.Equal(2, config.For(null).Settings.Count);
    }

    [Fact]
    public void The_Version_Changes_With_The_Content()
    {
        Assert.Equal(Read(Example).Version, Read(Example).Version);
        Assert.NotEqual(Read(Example).Version, Read(Example.Replace("1.2", "1.3")).Version);
    }

    private const string Good = "value: 1, rule: locked";

    [Theory]
    [InlineData("a.cfg", "S", "K", "value: 1, rule: lock", "'lock'")]
    [InlineData("a.cfg", "S", "K", "value: 1, rule: 1", "'1'")]
    [InlineData("a.cfg", "S", "K", "f12: hide", "'hide'")]
    [InlineData("a.cfg", "S", "K", "value: 7", "'7'")]
    [InlineData("a.cfg", "S", "K", "rule: locked", "'locked'")]
    [InlineData("a.cfg", "S", "K", "rule: start", "'start'")]
    [InlineData("a.cfg", "S", "K", "value: , rule: start", "''")]
    [InlineData("a.cfg", "S", "K", "value: 7, rule: own", "'7'")]
    [InlineData("a.cfg", "S", "K", "value: 1, rule: start, round: 0", "'0'")]
    [InlineData("a.cfg", "S", "K", "value: 1, rule: start, round: two", "'two'")]
    [InlineData("a.cfg", "S", "K", "value: 1, rule: locked, round: 2", "'2'")]
    [InlineData("a.cfg", "S", "K", "round: 2", "'2'")]
    [InlineData("a.cfg", "S", "K", "value: 1, rul: locked", "'rul'")]
    [InlineData("a.cfg", "S", "K", "value: [1], rule: locked", "value")]
    [InlineData("a.cfg", "S", "K", "value: \"a\\nb\", rule: locked", "line")]
    [InlineData("a.txt", "S", "K", Good, "a.txt")]
    [InlineData("*.cfg", "S", "K", Good, "*.cfg")]
    [InlineData("../a.cfg", "S", "K", Good, "../a.cfg")]
    [InlineData("x/../a.cfg", "S", "K", Good, "x/../a.cfg")]
    [InlineData("/a.cfg", "S", "K", Good, "/a.cfg")]
    [InlineData("C:/a.cfg", "S", "K", Good, "C:/a.cfg")]
    [InlineData("x\\a.cfg", "S", "K", Good, "x\\a.cfg")]
    [InlineData("BepInEx/config/a.cfg", "S", "K", Good, "BepInEx/config/a.cfg")]
    [InlineData("BepInEx.cfg", "S", "K", Good, "BepInEx.cfg")]
    [InlineData("com.madmanbeavis.narconet.cfg", "S", "K", Good, "com.madmanbeavis.narconet.cfg")]
    [InlineData("com.madmanbeavis.narconet.client.CFG", "S", "K", Good, "com.madmanbeavis.narconet.client.CFG")]
    [InlineData("a.cfg", "it's", "K", Good, "it's")]
    [InlineData("a.cfg", "S", "Size [m]", Good, "Size [m]")]
    public void Refuses(string file, string section, string key, string body, string named)
    {
        string yaml = $"admin:\n  \"{file.Replace("\\", "\\\\")}\":\n    \"{section}\":\n      \"{key}\": {{ {body} }}\n";
        string message = Assert.Throws<InvalidOperationException>(() => Read(yaml)).Message;

        Assert.Contains("admin", message);
        Assert.Contains(file, message);
        Assert.Contains(named, message);
        if (file == "a.cfg" && section == "S")
        {
            Assert.Contains(key, message);
        }
    }

    [Theory]
    [InlineData("everyone:\n  a.cfg:\n    S:\n      K: { value: 1, rule: start }\n      K: { value: 2, rule: start }", "K")]
    [InlineData("everyone:\n  a.cfg: { f12: hidden }\n  A.cfg: { f12: hidden }", "A.cfg")]
    [InlineData("admin:\n  a.cfg: { f12: hidden }\nAdmin:\n  b.cfg: { f12: hidden }", "Admin")]
    [InlineData("everyone:\n  a.cfg: { f12: hide }", "hide")]
    [InlineData("everyone:\n  a.cfg: { S: 5 }", "S")]
    [InlineData("everyone:\n  a.cfg: { S: { K: 5 } }", "K")]
    [InlineData("everyone:\n  a.cfg: { S: { K: } }", "K")]
    [InlineData("everyone: 5", "everyone")]
    [InlineData("- a", "settings.yaml")]
    [InlineData("everyone: {", "settings.yaml")]
    [InlineData("takesOver: abc", "abc")]
    [InlineData("takesOver: 0123456789abcdef0123456789abcdeg", "0123456789abcdef0123456789abcdeg")]
    public void Refuses_What_Is_Unclear(string yaml, string named) =>
        Assert.Contains(named, Assert.Throws<InvalidOperationException>(() => Read(yaml)).Message);
}
