using NarcoNet.Server.Generated;
using NarcoNet.Server.Models;
using NarcoNet.Tests.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Integration;

/// <summary>
///     A group's mods over HTTP. Nobody signs in with a password, so what counts is that every
///     endpoint stays silent about them for everyone the server does not place in the group.
/// </summary>
public class GroupWithholdingTests : IDisposable
{
    private const string Admin = "aaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Player = "bbbbbbbbbbbbbbbbbbbbbbbb";
    private const string Common = "BepInEx/plugins/Common.dll";
    private const string Folder = "BepInEx/plugins/AdminTool";
    private const string Tool = Folder + "/Tool.dll";

    private readonly string _root = Directory.CreateTempSubdirectory("narconet-withhold").FullName;

    public GroupWithholdingTests()
    {
        foreach (string file in new[] { Common, Tool, "Elsewhere/secret.txt" })
        {
            string full = Path.Combine(_root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, "content");
        }

        Directory.CreateDirectory(Path.Combine(_root, Folder, "Empty"));
    }

    public void Dispose()
    {
        Directory.Delete(_root, true);
        GC.SuppressFinalize(this);
    }

    private TestListener Build(params string[] syncPaths) => TestListener.Build(
        paths: TestPaths.Stock(_root),
        syncPaths: [.. syncPaths.Append("BepInEx/plugins").Select(path => new SyncPath(path))],
        profiles: new Dictionary<string, ProfileOverride>(StringComparer.OrdinalIgnoreCase)
        {
            ["headless"] = new() { ExclusionsToAdd = ["ui"] },
            ["admin"] = new() { Members = [Admin], Only = [Folder] },
        },
        players: [Admin, Player]);

    /// <summary>Everyone who must not learn of the mod: who they are, and what they ask for.</summary>
    public static TheoryData<string?, string?> Others => new()
    {
        { Player, null },
        { null, null },
        { Player, "admin" },
        { null, "admin" },
        { Player, "headless" },
        { Admin, "headless" },
        { "cccccccccccccccccccccccc", null },
    };

    private static async Task AssertKnowsNothingAsync(TestListener built, string? player, string? profile)
    {
        foreach (string route in new[]
                 {
                     NarcoNetRoutes.GetSyncPaths, NarcoNetRoutes.GetExclusions, NarcoNetRoutes.GetHashes,
                     NarcoNetRoutes.GetMods,
                 })
        {
            TestResponse response = await built.GetAsync(route, player, profile);

            Assert.Equal(200, response.Status);
            Assert.DoesNotContain("AdminTool", response.Body);
        }

        TestResponse fetched = await built.GetAsync(NarcoNetRoutes.FetchFile + Tool, player, profile);
        TestResponse unshared = await built.GetAsync(NarcoNetRoutes.FetchFile + "Elsewhere/secret.txt", player, profile);

        Assert.Equal(400, unshared.Status);
        Assert.Equal(unshared.Status, fetched.Status);
        Assert.NotEqual("content", fetched.Body);
    }

    [Fact]
    public async Task An_Admin_Gets_The_Mod()
    {
        TestListener built = Build();

        TestResponse hashes = await built.GetAsync(NarcoNetRoutes.GetHashes, Admin);

        Assert.Contains(Tool, hashes.Body);
        Assert.Contains(Common, hashes.Body);
        Assert.Equal("admin", hashes.Headers[NarcoNetHeaders.ProfileApplied]);
        Assert.Equal((200, "content"), await StatusAndBodyAsync(built, Tool, Admin));
    }

    [Theory]
    [MemberData(nameof(Others))]
    public async Task Others_Do_Not(string? player, string? profile)
    {
        TestListener built = Build();

        await AssertKnowsNothingAsync(built, player, profile);

        Assert.Contains(Common, (await built.GetAsync(NarcoNetRoutes.GetHashes, player, profile)).Body);
    }

    [Theory]
    [MemberData(nameof(Others))]
    public async Task Others_Do_Not_After_An_Admin_Filled_The_Cache(string? player, string? profile)
    {
        TestListener built = Build();
        await built.GetAsync(NarcoNetRoutes.GetHashes, Admin);

        await AssertKnowsNothingAsync(built, player, profile);
    }

    [Theory]
    [MemberData(nameof(Others))]
    public async Task A_Mod_That_Is_A_Sync_Path_Is_Withheld_Too(string? player, string? profile)
    {
        TestListener built = Build(Tool, Folder);

        await AssertKnowsNothingAsync(built, player, profile);
        Assert.Equal((200, "content"), await StatusAndBodyAsync(built, Tool, Admin));
    }

    [Fact]
    public async Task Another_Spelling_Of_The_Mod_Is_Refused()
    {
        TestListener built = Build();

        Assert.NotEqual(200, (await built.GetAsync(NarcoNetRoutes.FetchFile + "BepInEx/plugins/ADMINTOOL/tool.DLL", Player)).Status);
        Assert.NotEqual(200, (await built.GetAsync(NarcoNetRoutes.FetchFile + "BepInEx/plugins/x/../AdminTool/Tool.dll", Player)).Status);
        Assert.NotEqual(200, (await built.GetAsync(NarcoNetRoutes.FetchFile + "BepInEx/plugins/ADMINT~1/Tool.dll", Player)).Status);
    }

    [Fact]
    public async Task A_Refused_Name_Is_Not_Confirmed()
    {
        TestResponse response = await Build().GetAsync(NarcoNetRoutes.GetHashes, Player, "admin");

        Assert.Equal(string.Empty, response.Headers[NarcoNetHeaders.ProfileApplied]);
    }

    [Fact]
    public async Task Profiles_Lists_Only_What_A_Client_May_Ask_For()
    {
        Assert.Equal("[\"headless\"]", (await Build().GetAsync(NarcoNetRoutes.GetProfiles, Player)).Body);
    }

    private static async Task<(int, string)> StatusAndBodyAsync(TestListener built, string file, string player)
    {
        TestResponse response = await built.GetAsync(NarcoNetRoutes.FetchFile + file, player);

        return (response.Status, response.Body);
    }
}
