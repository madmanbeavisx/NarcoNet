using NarcoNet.Utilities.Settings;

namespace NarcoNet.Tests.Settings;

public class CfgTextTests
{
    private static readonly string[] Files = ["dynamicmaps.cfg", "fika.cfg", "sain.cfg"];

    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)).ReplaceLineEndings("\n");

    private static CfgEntry Entry(string text, string section, string key) =>
        new CfgText(text).Entries.Single(e => e.Section == section && e.Key == key);

    [Fact]
    public void Reads_A_Setting_With_Its_Explanation_And_Limits()
    {
        var maps = Fixture("dynamicmaps.cfg");

        var level = Entry(maps, "3. Progression", "Intel level required to show PMCs");
        Assert.Equal(("0", "Int32", "0", "3"), (level.Value, level.Type, level.Min, level.Max));
        Assert.NotEmpty(level.Description);

        var position = new CfgText(maps).Entries.Single(e => e.Key == "Mini-map position");
        Assert.Equal(["TopRight", "BottomRight", "TopLeft", "BottomLeft", "Custom"], position.Choices);
        Assert.False(position.Several);
    }

    [Fact]
    public void Reads_Explanations_Of_Several_Lines_And_Empty_Values()
    {
        var fika = Fixture("fika.cfg");

        Assert.Equal("Stops loot from spawning\nSpeeds up loading for debugging", Entry(fika, "Advanced", "No Loot").Description);
        Assert.True(Entry(fika, "Coop | Quest Sharing", "Quest Types").Several);
        var ip = Entry(fika, "Network", "Force IP");
        Assert.Equal(("", ""), (ip.Value, ip.Default));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Changing_A_Value_Changes_Only_Its_Line(string lineEnd)
    {
        foreach (var name in Files)
        {
            var text = Fixture(name).ReplaceLineEndings(lineEnd);
            var cfg = new CfgText(text);
            Assert.NotEmpty(cfg.Entries);
            foreach (var entry in cfg.Entries)
            {
                Assert.Equal(text, cfg.With(entry.Section, entry.Key, entry.Value));

                var changed = cfg.With(entry.Section, entry.Key, "new value");
                Assert.Equal("new value", Entry(changed, entry.Section, entry.Key).Value);
                var lines = text.Split(lineEnd).Zip(changed.Split(lineEnd)).Where(pair => pair.First != pair.Second);
                Assert.Equal($"{entry.Key} = new value", Assert.Single(lines).Second);
            }
        }
    }

    [Fact]
    public void Keeps_Values_With_Special_Signs()
    {
        Assert.Equal("b=c # d ü", Entry("[S]\na = b=c # d ü\n", "S", "a").Value);
        Assert.Equal("[S]\na = x=y # ü\n", new CfgText("[S]\na = 1\n").With("S", "a", "x=y # ü"));
    }

    [Fact]
    public void The_Last_Of_Two_Equal_Keys_Counts()
    {
        const string text = "[S]\na = 1\n[T]\na = 5\n[S]\na = 2\n";
        Assert.Equal("2", Entry(text, "S", "a").Value);
        Assert.Equal("[S]\na = 1\n[T]\na = 5\n[S]\na = 3\n", new CfgText(text).With("S", "a", "3"));
    }

    [Fact]
    public void Text_Before_The_First_Section_Has_No_Section() => Assert.Equal("1", Entry("a = 1\n[S]\nb = 2\n", "", "a").Value);

    [Fact]
    public void Lines_That_Are_No_Settings_Are_Ignored() =>
        Assert.Equal(["b"], new CfgText("[S]\nnonsense\n# a = 1\n\n = 4\n  b=2").Entries.Select(e => e.Key));

    [Fact]
    public void Adds_What_Is_Missing()
    {
        Assert.Equal("1", Entry(new CfgText("").With("A", "k", "1"), "A", "k").Value);
        Assert.Equal("0", Entry(new CfgText("a = 1").With("", "k", "0"), "", "k").Value);

        var text = new CfgText("[A]\nx = 1\n\n[B]\ny = 2").With("A", "k", "3");
        Assert.Equal("[A]\nx = 1\nk = 3\n\n[B]\ny = 2", text);
        Assert.Equal(["1", "3", "2", "4"], new CfgText(new CfgText(text).With("C", "z", "4")).Entries.Select(e => e.Value));
    }

    [Theory]
    [InlineData("a\nb = 1")]
    [InlineData("a\rb = 1")]
    public void A_Value_Cannot_Add_Lines(string value) =>
        Assert.Throws<ArgumentException>(() => new CfgText("[S]\na = 1\n").With("S", "a", value));
}
