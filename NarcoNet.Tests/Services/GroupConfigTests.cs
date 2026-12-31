using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;

namespace NarcoNet.Tests.Services;

/// <summary>Groups and first-time files, as an admin writes them in config.yaml.</summary>
public class GroupConfigTests : IDisposable
{
    private const string Member = "66112233445566778899aabb";

    private readonly string _root = Directory.CreateTempSubdirectory("narconet-groups").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, true);
        GC.SuppressFinalize(this);
    }

    private async Task<NarcoNetConfig> LoadAsync(string yaml)
    {
        string modDir = Path.Combine(_root, "SPT_Runtime", "user", "mods", "NarcoNet-Server");
        Directory.CreateDirectory(modDir);
        await File.WriteAllTextAsync(Path.Combine(modDir, "config.yaml"), yaml);

        return await new ConfigService(NullLogger<ConfigService>.Instance, TestPaths.Stock(_root)).LoadConfigAsync(modDir);
    }

    [Fact]
    public async Task Reads_A_Group()
    {
        NarcoNetConfig config = await LoadAsync($"""
            syncPaths:
              - BepInEx/plugins
            exclusions: []
            profiles:
              headless:
                exclusions:
                  add: ['**/x']
              admin:
                fikaAdmins: true
                members: [{Member}]
                only:
                  - BepInEx/plugins/AdminTool
            """);

        ProfileOverride admin = config.Profiles["admin"];
        Assert.True(admin.FikaAdmins);
        Assert.Equal([Member], admin.Members);
        Assert.Equal(["BepInEx/plugins/AdminTool"], admin.Only);
        Assert.True(admin.IsGroup);
        Assert.False(config.Profiles["headless"].IsGroup);
        Assert.Equal(["headless", "admin"], config.ProfileOrder);
    }

    [Fact]
    public async Task Reads_First_Time_Files_In_Both_Forms()
    {
        NarcoNetConfig config = await LoadAsync("""
            syncPaths:
              - BepInEx/plugins
            exclusions: []
            firstTime:
              - BepInEx/plugins/SAIN/Presets/**
              - path: a/b.json
                round: 2
            profiles:
              guests:
                firstTime:
                  add: [c/d.json]
                  remove: [a/b.json]
            """);

        Assert.Equal([new FirstTimeRule("BepInEx/plugins/SAIN/Presets/**", 1), new FirstTimeRule("a/b.json", 2)], config.FirstTime);
        Assert.Equal([new FirstTimeRule("c/d.json")], config.Profiles["guests"].FirstTimeToAdd);
        Assert.Equal(["a/b.json"], config.Profiles["guests"].FirstTimeToRemove);
    }

    [Fact]
    public async Task A_Config_Without_The_New_Keys_Has_No_Groups()
    {
        NarcoNetConfig config = await LoadAsync(ConfigService.DefaultYamlConfig);

        Assert.Empty(config.FirstTime);
        Assert.NotEmpty(config.Profiles);
        Assert.DoesNotContain(config.Profiles.Values, profile => profile.IsGroup);
    }

    [Theory]
    [InlineData("admin", "members: [Beaver]", "Beaver")]
    [InlineData("admin", "only: [BepInEx/plugins/AdminTool]", "BepInEx/plugins/AdminTool")]
    [InlineData("admin", "firstTime: { add: [{ path: a.json, round: 0 }] }", "a.json")]
    [InlineData("admin", "firstTime: { add: [{ path: a.json, round: soon }] }", "a.json")]
    [InlineData("admin", "firstTime: { add: ['a\\b.json'] }", "a\\b.json")]
    [InlineData("admin", "{ fikaAdmins: maybe }", "maybe")]
    [InlineData("admin", "{ fikaAdmins: true, only: ['BepInEx\\plugins\\AdminTool'] }", "BepInEx\\plugins\\AdminTool")]
    [InlineData("admin", "{ fikaAdmins: true, only: [''] }", "only")]
    [InlineData("admin", "{ fikaAdmins: true, only: BepInEx/plugins/AdminTool }", "BepInEx/plugins/AdminTool")]
    [InlineData("admin", "{ fikaAdmins: true, only: [BepInEx/plugins] }", "BepInEx/plugins")]
    [InlineData("admin", "{ fikaAdmins: true, only: ['BepInEx/plugins/**'] }", "BepInEx/plugins/**")]
    [InlineData("admin", "{ fikaAdmins: true, only: [BepInEx/patchers] }", "BepInEx/patchers")]
    [InlineData("admin", "{ fikaAdmins: true, only: [BepInEx/plugins/Fika] }", "BepInEx/plugins/Fika")]
    [InlineData("admin", "{ fikaAdmins: true, only: [BepInEx/plugins/sptushonka] }", "BepInEx/plugins/sptushonka")]
    [InlineData("admin", "{ fikaAdmins: true, only: [BepInEx/plugins/MadManBeavis-NarcoNet] }", "BepInEx/plugins/MadManBeavis-NarcoNet")]
    [InlineData("admin", "{ fikaAdmins: true, only: [BepInEx/patchers/MadManBeavis-NarcoNet] }", "BepInEx/patchers/MadManBeavis-NarcoNet")]
    [InlineData("admin", "{ fikaAdmins: true, only: [BepInEx/patchers/MadManBeavis-NarcoNet/NarcoNet.Patcher.dll] }", "NarcoNet.Patcher.dll")]
    [InlineData("headless", "fikaAdmins: true", "headless")]
    [InlineData("admin", "{ fikaAdmins: true, Only: [BepInEx/plugins/AdminTool] }", "Only")]
    [InlineData("admin", "{ fikaAdmins: true, onyl: [BepInEx/plugins/AdminTool] }", "onyl")]
    [InlineData("admin", "{ fikaAdmins: true, mods: [BepInEx/plugins/AdminTool] }", "mods")]
    [InlineData("admin", "member: [66112233445566778899aabb]", "member")]
    [InlineData("admin", "firsttime: { add: [a.json] }", "firsttime")]
    [InlineData("admin", "{ fikaAdmins: true, only: [../BepInEx/plugins/AdminTool.dll] }", "../BepInEx/plugins/AdminTool.dll")]
    [InlineData("admin", "{ fikaAdmins: true, only: [./BepInEx/plugins/AdminTool.dll] }", "./BepInEx/plugins/AdminTool.dll")]
    [InlineData("admin", "{ fikaAdmins: true, only: [/BepInEx/plugins/AdminTool.dll] }", "/BepInEx/plugins/AdminTool.dll")]
    [InlineData("admin", "{ fikaAdmins: true, only: ['C:/SPT/BepInEx/plugins/AdminTool.dll'] }", "C:/SPT/BepInEx/plugins/AdminTool.dll")]
    [InlineData("admin", "{ fikaAdmins: true, only: [user/mods/AdminTool] }", "user/mods/AdminTool")]
    [InlineData("admin", "firstTime: { add: [../BepInEx/config/a.cfg] }", "../BepInEx/config/a.cfg")]
    public async Task Refuses(string profile, string body, string value)
    {
        string yaml = $"syncPaths:\n  - BepInEx/plugins\nexclusions: []\nprofiles:\n  {profile}:\n    {body}\n";

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => LoadAsync(yaml));

        Assert.Contains($"'{profile}'", refused.Message);
        Assert.Contains(value, refused.Message);
    }

    [Fact]
    public async Task An_Unknown_Key_In_An_Ordinary_Profile_Still_Loads()
    {
        // Such a config worked before there were groups, and an update must not stop its server.
        NarcoNetConfig config = await LoadAsync(
            "syncPaths:\n  - BepInEx/plugins\nexclusions: []\nprofiles:\n  mirror:\n    description: second server\n");

        Assert.False(config.Profiles["mirror"].IsGroup);
    }

    [Fact]
    public async Task Refuses_A_Round_Of_Zero_For_Everyone()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => LoadAsync(
            "syncPaths:\n  - BepInEx/plugins\nexclusions: []\nfirstTime:\n  - { path: a.json, round: 0 }\n"));

        Assert.Contains("a.json", refused.Message);
    }
}
