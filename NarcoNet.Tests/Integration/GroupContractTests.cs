using System.Text.Json;

using NarcoNet.Server.Generated;
using NarcoNet.Server.Models;
using NarcoNet.Tests.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Integration;

/// <summary>What the server tells a client about groups and first-time files.</summary>
public class GroupContractTests : IDisposable
{
    private const string Admin = "aaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Player = "bbbbbbbbbbbbbbbbbbbbbbbb";
    private const string Plugins = "BepInEx/plugins";
    private const string Patchers = "BepInEx/patchers";
    private const string Common = Plugins + "/Common.dll";
    private const string Tool = Plugins + "/AdminTool/Tool.dll";
    private const string Preset = Plugins + "/SAIN/Presets/hard.json";
    private const string OwnPlugin = Plugins + "/MadManBeavis-NarcoNet/NarcoNet.dll";

    private readonly string _root = Directory.CreateTempSubdirectory("narconet-contract").FullName;

    public GroupContractTests()
    {
        foreach (string file in new[] { Common, Tool, Preset, OwnPlugin, NarcoNetConstants.PatcherFile })
        {
            string full = Path.Combine(_root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, "content");
        }

        Directory.CreateDirectory(Path.Combine(_root, Plugins, "SAIN", "Presets", "Empty"));
    }

    public void Dispose()
    {
        Directory.Delete(_root, true);
        GC.SuppressFinalize(this);
    }

    private TestListener Build(List<FirstTimeRule> firstTime, ProfileOverride? admin = null)
    {
        TestListener built = TestListener.Build(
            paths: TestPaths.Stock(_root),
            syncPaths: [new SyncPath(Plugins), new SyncPath(Patchers)],
            firstTime: firstTime,
            profiles: new Dictionary<string, ProfileOverride>(StringComparer.OrdinalIgnoreCase)
            {
                ["admin"] = admin ?? new ProfileOverride { Members = [Admin], Only = [$"{Plugins}/AdminTool"] },
            },
            players: [Admin, Player]);

        return built;
    }

    private static async Task<JsonElement> FileAsync(TestListener built, string player, string file, string path = Plugins)
    {
        TestResponse response = await built.GetAsync(NarcoNetRoutes.GetHashes, player);

        return JsonDocument.Parse(response.Body).RootElement.GetProperty(path).GetProperty(file).Clone();
    }

    private static int? Once(JsonElement file) => file.TryGetProperty("Once", out JsonElement once) ? once.GetInt32() : null;

    [Fact]
    public async Task Marks_Group_Files()
    {
        TestListener built = Build([]);

        Assert.True((await FileAsync(built, Admin, Tool)).GetProperty("Group").GetBoolean());
        Assert.False((await FileAsync(built, Admin, Common)).TryGetProperty("Group", out _));
    }

    [Fact]
    public async Task Marks_First_Time_Files_With_Their_Round()
    {
        TestListener built = Build([new($"{Plugins}/SAIN/Presets/**"), new("**/hard.json", 3), new(Common)]);

        Assert.Equal(3, Once(await FileAsync(built, Player, Preset)));
        Assert.Equal(1, Once(await FileAsync(built, Player, Common)));
    }

    [Fact]
    public async Task An_Ordinary_File_Has_No_Marks()
    {
        JsonElement file = await FileAsync(Build([new(Preset)]), Player, Common);

        Assert.Equal(["Hash", "Directory"], file.EnumerateObject().Select(property => property.Name));
    }

    [Fact]
    public async Task A_Folder_Is_Never_A_First_Time_File()
    {
        JsonElement folder = await FileAsync(Build([new($"{Plugins}/SAIN")]), Player, $"{Plugins}/SAIN/Presets/Empty");

        Assert.Null(Once(folder));
    }

    [Fact]
    public async Task Own_Files_Are_Never_First_Time_Files()
    {
        // They would stop updating, and an outdated client can no longer sync at all.
        TestListener built = Build([new("BepInEx/**")]);

        Assert.Null(Once(await FileAsync(built, Player, OwnPlugin)));
        Assert.Null(Once(await FileAsync(built, Player, NarcoNetConstants.PatcherFile, Patchers)));
    }

    [Fact]
    public async Task A_Profile_Changes_First_Time_Rules()
    {
        TestListener built = Build([new(Preset)], new ProfileOverride
        {
            Members = [Admin],
            FirstTimeToAdd = [new(Common, 2)],
            FirstTimeToRemove = [Preset],
        });

        Assert.Equal(2, Once(await FileAsync(built, Admin, Common)));
        Assert.Null(Once(await FileAsync(built, Admin, Preset)));
        Assert.Null(Once(await FileAsync(built, Player, Common)));
        Assert.Equal(1, Once(await FileAsync(built, Player, Preset)));
    }

    [Theory]
    [InlineData(Admin, Player)]
    [InlineData(Player, Admin)]
    public async Task A_File_That_Changes_Rule_Is_Marked_Anew_For_Each_Profile(string first, string second)
    {
        TestListener built = Build([new(Preset)], new ProfileOverride { Members = [Admin], FirstTimeToRemove = [Preset] });

        foreach (string player in new[] { first, second, first })
        {
            Assert.Equal(player == Player ? 1 : null, Once(await FileAsync(built, player, Preset)));
        }
    }

    [Theory]
    [InlineData(Admin, "known")]
    [InlineData(Player, "known")]
    [InlineData(null, "unknown")]
    [InlineData("cccccccccccccccccccccccc", "unknown")]
    public async Task Says_Whether_It_Knows_The_Player(string? player, string expected)
    {
        TestListener built = Build([]);

        foreach (string route in new[] { NarcoNetRoutes.GetSyncPaths, NarcoNetRoutes.GetHashes })
        {
            Assert.Equal(expected, (await built.GetAsync(route, player)).Headers[NarcoNetHeaders.PlayerIdentity]);
        }
    }

    [Fact]
    public async Task Offers_Both_Folders_To_An_Old_Client_And_Calls_It_Unknown()
    {
        TestListener built = Build([]);
        built.Listener.Initialize(
            new NarcoNetConfig
            {
                SyncPaths = [new SyncPath(Plugins)],
                Exclusions = [],
                SelfUpdatePaths = [.. NarcoNetConstants.OwnClientFolders.Select(folder => new SyncPath(folder))],
            }, "9.8.7");

        TestResponse response = await built.GetAsync(NarcoNetRoutes.GetHashes, Player, clientVersion: "0.0.1");
        TestResponse paths = await built.GetAsync(NarcoNetRoutes.GetSyncPaths, Player, clientVersion: "0.0.1");

        Assert.Equal(NarcoNetConstants.OwnClientFolders,
            JsonDocument.Parse(paths.Body).RootElement.EnumerateArray().Select(path => path.GetProperty("Path").GetString()));
        Assert.Equal("unknown", response.Headers[NarcoNetHeaders.PlayerIdentity]);
    }

    [Fact]
    public async Task A_Client_That_Is_Too_Old_Leaves_First_Time_Files_Alone()
    {
        // It does not know what "once" means, and would replace the player's copy at every start. It is
        // only gated when the server has the plugin to give it, which the default config excludes.
        TestListener built = Build([new(Preset)]);

        Assert.NotEmpty((await FileAsync(built, Player, Preset)).GetProperty("Hash").GetString()!);

        TestResponse old = await built.GetAsync(NarcoNetRoutes.GetHashes, Player, clientVersion: "2.0.0");
        JsonElement files = JsonDocument.Parse(old.Body).RootElement.GetProperty(Plugins);
        Assert.Equal(string.Empty, files.GetProperty(Preset).GetProperty("Hash").GetString());
        Assert.NotEmpty(files.GetProperty(Common).GetProperty("Hash").GetString()!);

        // One listing is cached for both, and must not come back changed.
        Assert.NotEmpty((await FileAsync(built, Player, Preset)).GetProperty("Hash").GetString()!);
    }

    [Fact]
    public async Task The_Server_Id_Survives_A_Restart()
    {
        string first = (await Build([]).GetAsync(NarcoNetRoutes.GetHashes)).Headers[NarcoNetHeaders.ServerId];
        string second = (await Build([]).GetAsync(NarcoNetRoutes.GetHashes)).Headers[NarcoNetHeaders.ServerId];

        Assert.True(Guid.TryParse(first, out _));
        Assert.Equal(first, second);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not an id\r\nx: y")]
    public async Task A_Damaged_Server_Id_Is_Replaced(string content)
    {
        string file = Path.Combine(_root, "SPT_Runtime/user/mods/NarcoNet-Server/data/server-id.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, content);

        string id = (await Build([]).GetAsync(NarcoNetRoutes.GetHashes)).Headers[NarcoNetHeaders.ServerId];

        Assert.True(Guid.TryParse(id, out _));
        Assert.Equal(id, (await File.ReadAllTextAsync(file)).Trim());
    }

    [Fact]
    public async Task A_Server_Id_That_Cannot_Be_Stored_Is_Still_The_Same_Every_Time()
    {
        // A folder where the file should be: neither readable nor writable.
        Directory.CreateDirectory(Path.Combine(_root, "SPT_Runtime/user/mods/NarcoNet-Server/data/server-id.txt"));

        string first = (await Build([]).GetAsync(NarcoNetRoutes.GetHashes)).Headers[NarcoNetHeaders.ServerId];
        string second = (await Build([]).GetAsync(NarcoNetRoutes.GetHashes)).Headers[NarcoNetHeaders.ServerId];

        Assert.True(Guid.TryParse(first, out _));
        Assert.Equal(first, second);
    }
}
