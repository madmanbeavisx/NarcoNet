using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

using NarcoNet.Utilities;
using NarcoNet.Utilities.Settings;

namespace NarcoNet.Tests.Settings;

/// <summary>What the patcher does in a game folder before the mods load.</summary>
public sealed class StartupSettingsTests : IDisposable
{
    private const string Server = "aaaaaaaa-1111-1111-1111-111111111111";
    private const string Address = "https://1.2.3.4:6969";
    private const string Admin = "0123456789abcdef01234567";
    private const string Friend = "abcdefabcdefabcdefabcdef";
    private const string Cfg = "[Map]\nBosses = true\nZoom = 1.5\n";

    private readonly string _root = Directory.CreateTempSubdirectory("narconet-startup").FullName;
    private readonly List<string> _log = [];
    private readonly StoredRules _stored = new();

    public StartupSettingsTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, NarcoNetConstants.ClientConfigDirectory));
        File.WriteAllText(Cfgs("maps.cfg"), Cfg);
        _stored.SetAddress(Address, Server);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Cfgs(string name) => Path.Combine(_root, NarcoNetConstants.ClientConfigDirectory, name);
    private string Data(string name) => Path.Combine(_root, NarcoNetConstants.DataDirectoryName, name);
    private string Text(string name = "maps.cfg") => File.ReadAllText(Cfgs(name));

    private static SettingRule Rule(SettingRuleKind kind, string key, string value, string file = "maps.cfg", int round = 1) =>
        new(file, "Map", key, value, kind, round, MenuChoice.Shown);

    private static SettingRule Locked(string key, string value, string file = "maps.cfg") => Rule(SettingRuleKind.Locked, key, value, file);
    private static SettingRule Start(string key, string value, int round = 1) => Rule(SettingRuleKind.Start, key, value, round: round);

    private void Give(string player, params SettingRule[] rules)
    {
        _stored.Set(Server, player, new SettingRules(SettingRules.CurrentFormat, rules, []));
        Assert.True(_stored.Save(Data(StoredRules.FileName), _log.Add));
    }

    private void Play(string? player = Admin, string address = Address) =>
        StartupSettings.Apply(_root, player is null ? ["game.exe"] : ["game.exe", $"-token={player}", $"-config={{'BackendUrl':'{address}'}}"], _log.Add);

    [Fact]
    public void Writes_Values_Before_The_Mods_Load()
    {
        Give(Admin, Locked("Bosses", "false"), Start("Zoom", "2"));
        Play();
        Assert.Equal("[Map]\nBosses = false\nZoom = 2\n", Text());
        Assert.Empty(_log);
    }

    [Fact]
    public void Uses_The_Rules_Of_The_Account_That_Plays()
    {
        Give(Admin, Locked("Zoom", "2"));
        Give(Friend, Locked("Zoom", "3"));
        Play(Friend);
        Assert.Contains("Zoom = 3", Text());
        Play(Admin);
        Assert.Contains("Zoom = 2", Text());
    }

    [Fact]
    public void An_Unknown_Address_Changes_Nothing()
    {
        Give(Admin, Locked("Zoom", "2"));
        Play(address: "https://5.6.7.8:6969");
        Assert.Equal(Cfg, Text());
        Assert.Empty(_log);
    }

    [Fact]
    public void An_Account_Without_Rules_Changes_Nothing()
    {
        Give(Admin, Locked("Zoom", "2"));
        Play(Friend);
        Assert.Equal(Cfg, Text());
        Assert.Empty(_log);
    }

    [Fact]
    public void Without_Arguments_Nothing_Happens()
    {
        Give(Admin, Locked("Zoom", "2"));
        Play(player: null);
        Assert.Equal(Cfg, Text());
        Assert.Empty(_log);
    }

    [Fact]
    public void Without_Stored_Rules_Nothing_Happens()
    {
        Play();
        Assert.Equal(Cfg, Text());
        Assert.Empty(_log);
        Assert.False(Directory.Exists(Path.Combine(_root, NarcoNetConstants.DataDirectoryName)));
    }

    [Fact]
    public void A_Starting_Value_Is_Written_Once()
    {
        Give(Admin, Start("Zoom", "2"));
        Play();
        Assert.Contains("Zoom = 2", Text());

        File.WriteAllText(Cfgs("maps.cfg"), Cfg);
        Play();
        Assert.Equal(Cfg, Text());

        Give(Admin, Start("Zoom", "3", round: 2));
        Play();
        Assert.Contains("Zoom = 3", Text());
    }

    [Fact]
    public void Another_Account_Does_Not_Get_It_Again()
    {
        Give(Admin, Start("Zoom", "2"));
        Give(Friend, Start("Zoom", "2"));
        Play(Admin);
        File.WriteAllText(Cfgs("maps.cfg"), Cfg);
        Play(Friend);
        Assert.Equal(Cfg, Text());
    }

    [Fact]
    public void Starting_Values_Wait_While_The_List_Is_In_Use()
    {
        Give(Admin, Start("Zoom", "2"));
        Play();
        File.WriteAllText(Cfgs("maps.cfg"), Cfg);
        Give(Admin, Start("Zoom", "3", round: 2), Locked("Bosses", "false"));
        using (new FileStream(Data(ReceivedValues.FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Play();
        }

        Assert.Equal(Cfg.Replace("Bosses = true", "Bosses = false"), Text());
        Assert.Single(_log);
    }

    [Fact]
    public void A_Read_Only_Cfg_Does_Not_Stop_The_Others()
    {
        File.WriteAllText(Cfgs("a.cfg"), Cfg);
        Give(Admin, Locked("Bosses", "false", "a.cfg"), Locked("Bosses", "false"));
        var file = new FileInfo(Cfgs("a.cfg")) { IsReadOnly = true };
        try
        {
            Play();
        }
        finally
        {
            file.IsReadOnly = false;
        }

        Assert.Contains("Bosses = false", Text());
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(Cfg, Text("a.cfg"));
            Assert.Contains("a.cfg", Assert.Single(_log));
        }
    }

    [Theory]
    [InlineData("{ damaged")]
    [InlineData("")]
    [InlineData("{\"format\":9}")]
    public void Damaged_Rules_Change_Nothing(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Data("x"))!);
        File.WriteAllText(Data(StoredRules.FileName), text);
        Play();
        Assert.Equal(Cfg, Text());
        Assert.Single(_log);
    }

    [Fact]
    public void Makes_A_Cfg_That_Is_Not_There_Yet()
    {
        Give(Admin, Locked("Bosses", "false", "new.cfg"));
        Play();
        Assert.Equal("false", new CfgText(Text("new.cfg")).Entries.Single().Value);
    }

    [Fact]
    public void The_Patcher_Needs_No_Other_Dll_Of_Ours()
    {
        using var file = new PEReader(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "NarcoNet.Patcher.dll")));
        MetadataReader reader = file.GetMetadataReader();
        Assert.All(reader.AssemblyReferences.Select(handle => reader.GetString(reader.GetAssemblyReference(handle).Name)),
            name => Assert.True(name.StartsWith("System.") || name.StartsWith("BepInEx."), name));
    }
}
