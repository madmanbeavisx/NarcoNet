using NarcoNet.Utilities.Settings;

namespace NarcoNet.Tests.Settings;

public sealed class StoredRulesTests : IDisposable
{
    private const string Server = "aaaaaaaa-1111-1111-1111-111111111111";
    private const string Other = "bbbbbbbb-2222-2222-2222-222222222222";
    private const string Admin = "0123456789abcdef01234567";
    private const string Friend = "abcdefabcdefabcdefabcdef";

    private readonly string _temp = Directory.CreateTempSubdirectory("narconet-stored").FullName;
    private readonly List<string> _log = [];

    private string FilePath => Path.Combine(_temp, "NarcoNet_Data", StoredRules.FileName);

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private static SettingRules Rules(string value) => new(SettingRules.CurrentFormat,
        [new SettingRule("a.cfg", "S", "K", value, SettingRuleKind.Locked, 1, MenuChoice.Greyed)], []);

    private StoredRules Load(bool expectReadable = true)
    {
        StoredRules stored = StoredRules.Load(FilePath, _log.Add, out bool readable);
        Assert.Equal(expectReadable, readable);
        return stored;
    }

    private void Write(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, text);
    }

    private static string? ValueOf(SettingRules? rules) => rules?.Settings.Single().Value;

    [Fact]
    public void Keeps_Rules_Apart_By_Server_And_Player()
    {
        StoredRules stored = Load();
        stored.Set(Server, Admin, Rules("1"));
        stored.Set(Server, Friend, Rules("2"));
        stored.Set(Other, Admin, Rules("3"));
        Assert.True(stored.Save(FilePath, _log.Add));

        StoredRules read = Load();
        Assert.Equal(("1", "2", "3"), (ValueOf(read.Of(Server, Admin)), ValueOf(read.Of(Server, Friend)), ValueOf(read.Of(Other, Admin))));
        Assert.Null(read.Of(Other, Friend));
        Assert.Empty(_log);
        Assert.Equal([StoredRules.FileName], Directory.GetFiles(Path.GetDirectoryName(FilePath)!).Select(Path.GetFileName));
    }

    [Fact]
    public void A_Second_Address_Leads_To_The_Same_Server()
    {
        StoredRules stored = Load();
        stored.SetAddress("https://1.2.3.4:6969/", Server);
        stored.SetAddress("https://Spt.Example:6969", Server);
        stored.Save(FilePath, _log.Add);

        StoredRules read = Load();
        Assert.Equal(Server, read.ServerAt("https://1.2.3.4:6969"));
        Assert.Equal(Server, read.ServerAt("HTTPS://spt.example:6969/"));
        Assert.Null(read.ServerAt("https://1.2.3.4:7000"));
    }

    [Fact]
    public void An_Address_Can_Move_To_Another_Server()
    {
        StoredRules stored = Load();
        stored.SetAddress("https://host", Server);
        stored.SetAddress("https://host", Other);
        Assert.Equal(Other, stored.ServerAt("https://host"));
    }

    [Fact]
    public void Ids_Compare_Without_Regard_To_Case()
    {
        StoredRules stored = Load();
        stored.Set(Server.ToUpperInvariant(), Admin.ToUpperInvariant(), Rules("1"));
        stored.Save(FilePath, _log.Add);
        Assert.Equal("1", ValueOf(Load().Of(Server, Admin)));
    }

    [Theory]
    [InlineData("{ damaged")]
    [InlineData("null")]
    [InlineData("{\"format\":2}")]
    [InlineData("[]")]
    public void A_Damaged_File_Is_Not_Readable_And_Empty(string text)
    {
        Write(text);
        StoredRules stored = Load(expectReadable: false);
        Assert.Null(stored.Of(Server, Admin));
        Assert.Single(_log);
    }

    [Fact]
    public void One_Damaged_Entry_Does_Not_Take_The_Others_Along()
    {
        Write($$"""
            { "format": 1, "addresses": { "https://host": null, "https://1.2.3.4:6969": "{{Server}}" },
              "servers": { "{{Server}}": { "{{Friend}}": { "format": 1 }, "{{Admin}}": {{Rules("1").Write()}} }, "{{Other}}": null } }
            """);
        StoredRules stored = Load();
        Assert.Equal("1", ValueOf(stored.Of(Server, Admin)));
        Assert.Null(stored.Of(Server, Friend));
        Assert.Equal(Server, stored.ServerAt("https://1.2.3.4:6969"));
    }

    [Fact]
    public void A_File_That_Cannot_Be_Written_Is_Told()
    {
        Write("{\"format\":1}");
        StoredRules stored = Load();
        using (new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(stored.Save(FilePath, _log.Add));
        }

        Assert.Single(_log);
    }

    /// <summary>The Go test TestWritesTheFileThatTheGameClientReads writes exactly this file.</summary>
    [Fact]
    public void Reads_What_The_Standalone_Client_Wrote()
    {
        StoredRules stored = StoredRules.Load(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "standalone-settings.json"), _log.Add, out bool readable);

        Assert.True(readable);
        Assert.Equal(Server, stored.ServerAt("https://1.2.3.4:6969/"));
        SettingRules rules = Assert.IsType<SettingRules>(stored.Of(Server, Admin));
        Assert.Equal(new SettingRule("a.cfg", "S", "K", "12", SettingRuleKind.Locked, 1, MenuChoice.Greyed), rules.Settings.Single());
        Assert.Equal(new FileMenuRule("b.cfg", MenuChoice.Hidden), rules.Files.Single());
        Assert.Equal("manager", rules.TakesOver);
    }
}
