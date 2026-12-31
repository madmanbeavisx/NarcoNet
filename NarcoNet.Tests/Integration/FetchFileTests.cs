using System.Diagnostics;
using System.Text;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Generated;
using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Tests.Services;
using NarcoNet.Utilities;

using SPTarkov.Server.Core.Models.Common;

namespace NarcoNet.Tests.Integration;

/// <summary>
///     What a client can download by naming it.
///
///     Nobody has to sign in to ask, so a file that is merely left off the listing is not withheld:
///     anyone can request it by name. Fetch must refuse what the walk leaves out, and must go on
///     serving everything the walk lists.
/// </summary>
public class FetchFileTests : IDisposable
{
    private const string Plugins = "BepInEx/plugins";
    private const string ServerMods = "SPT_Runtime/user/mods";
    private const string OwnFolder = ServerMods + "/NarcoNet-Server";
    private const string KeyFile = OwnFolder + "/data/upload-key.txt";
    private const string FikaSettings = ServerMods + "/fika-server/assets/configs";

    private readonly string _root = Directory.CreateTempSubdirectory("narconet-fetch").FullName;
    private readonly List<string> _links = [];

    private string ModPath => Disk(OwnFolder);

    public FetchFileTests()
    {
        Directory.CreateDirectory(ModPath);
    }

    public void Dispose()
    {
        // Links first and on their own, so the recursive delete never follows one.
        foreach (string link in _links)
        {
            try { Directory.Delete(link); } catch (IOException) { /* best effort */ }
        }

        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private string Disk(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string content = "content")
    {
        string full = Disk(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    /// <summary>A junction on Windows, where a symbolic link needs rights a test run may not have.</summary>
    private void Link(string relative, string target)
    {
        string link = Disk(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);

        if (OperatingSystem.IsWindows())
        {
            using Process made = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{Disk(target)}\"")
            {
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            })!;
            made.WaitForExit();
            Assert.Equal(0, made.ExitCode);
        }
        else
        {
            Directory.CreateSymbolicLink(link, Disk(target));
        }

        _links.Add(link);
    }

    private TestListener Build(
        SyncPath[] syncPaths, string[]? exclusions = null, Dictionary<string, ProfileOverride>? profiles = null,
        ServerPathService? paths = null) =>
        TestListener.Build(
            paths: paths ?? TestPaths.Stock(_root),
            modPath: ModPath,
            upload: new UploadSettings(true, 0),
            syncPaths: [.. syncPaths],
            exclusions: [.. exclusions ?? []],
            profiles: profiles);

    /// <summary>The config a new server writes for itself, read back the way the server reads it.</summary>
    private async Task<TestListener> BuildWithDefaultConfigAsync()
    {
        ServerPathService paths = TestPaths.Stock(_root);
        TestListener built = TestListener.Build(
            paths: paths, modPath: ModPath, upload: new UploadSettings(true, 0), initialize: false);
        built.Listener.Initialize(
            await new ConfigService(NullLogger<ConfigService>.Instance, paths).LoadConfigAsync(ModPath), "9.8.7");

        return built;
    }

    private static async Task<(int Status, string Body)> FetchAsync(
        TestListener built, string path, string? profile = null, string? clientVersion = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = NarcoNetRoutes.FetchFile + path;
        context.Request.Method = HttpMethods.Get;

        if (profile != null)
        {
            context.Request.Headers[NarcoNetHeaders.Profile] = profile;
        }

        if (clientVersion != null)
        {
            context.Request.Headers[NarcoNetHeaders.ClientVersion] = clientVersion;
        }

        using var body = new MemoryStream();
        context.Response.Body = body;
        await built.Listener.HandleAsync(MongoId.Empty(), context);

        return (context.Response.StatusCode, Encoding.UTF8.GetString(body.ToArray()));
    }

    private static async Task AssertServedAsync(TestListener built, string path, string content = "content", string? profile = null)
    {
        Assert.Equal((200, content), await FetchAsync(built, path, profile));
    }

    private static async Task AssertRefusedAsync(TestListener built, string path, string? profile = null)
    {
        (int status, string body) = await FetchAsync(built, path, profile);

        Assert.Equal(400, status);
        Assert.NotEqual("content", body);
    }

    private static async Task<List<string>> ListedAsync(TestListener built, params SyncPath[] syncPaths)
    {
        var profile = new ResolvedProfile(string.Empty, ProfileOutcome.Base, [.. syncPaths], [], []);

        return [.. (await built.Sync.HashModFilesAsync([.. syncPaths], profile)).Values.SelectMany(files => files.Keys)];
    }

    // ---- the upload key ---------------------------------------------------------------------

    [Fact]
    public async Task The_Upload_Key_Is_Refused_Under_The_Default_Config()
    {
        TestListener built = await BuildWithDefaultConfigAsync();
        Assert.True(File.Exists(Disk(KeyFile)));

        (int status, string body) = await FetchAsync(built, KeyFile);

        Assert.Equal(400, status);
        Assert.False(body.Contains(built.Key!, StringComparison.Ordinal), "the response carries the upload key");
    }

    [Fact]
    public async Task The_Data_Folder_Is_Refused_When_Nothing_Excludes_It()
    {
        await AssertRefusedAsync(Build([new SyncPath(ServerMods)]), KeyFile);
    }

    [Theory]
    [InlineData(OwnFolder + "/data")]
    [InlineData(KeyFile)]
    public async Task The_Data_Folder_Is_Refused_When_A_Sync_Path_Names_It(string syncPath)
    {
        await AssertRefusedAsync(Build([new SyncPath(syncPath)]), KeyFile);
    }

    [Fact]
    public async Task The_Data_Folder_Is_Refused_When_A_Profile_Drops_The_Exclusion()
    {
        TestListener built = Build(
            [new SyncPath(ServerMods)], [OwnFolder + "/data"],
            new Dictionary<string, ProfileOverride>(StringComparer.OrdinalIgnoreCase)
            {
                ["headless"] = new() { ExclusionsToRemove = [OwnFolder + "/data"] },
            });

        await AssertRefusedAsync(built, KeyFile, profile: "headless");
    }

    [Theory]
    [InlineData(OwnFolder + "/data", "BepInEx/plugins/Linked/upload-key.txt")]
    [InlineData(OwnFolder, "BepInEx/plugins/Linked/data/upload-key.txt")]
    [InlineData("SPT_Runtime", "BepInEx/plugins/Linked/user/mods/NarcoNet-Server/data/upload-key.txt")]
    public async Task The_Data_Folder_Is_Refused_Through_A_Link(string target, string requested)
    {
        TestListener built = Build([new SyncPath(Plugins)]);
        Link("BepInEx/plugins/Linked", target);
        Assert.True(File.Exists(Disk(requested)));

        await AssertRefusedAsync(built, requested);
    }

    /// <summary>Listing what fetch refuses would leave every client retrying a download it can never have.</summary>
    [Theory]
    [InlineData(ServerMods)]
    [InlineData(OwnFolder + "/data")]
    [InlineData(KeyFile)]
    public async Task The_Data_Folder_Is_Not_Listed_Either(string syncPath)
    {
        TestListener built = Build([new SyncPath(syncPath)]);

        Assert.DoesNotContain(await ListedAsync(built, new SyncPath(syncPath)),
            path => path.Contains("NarcoNet-Server/data", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task The_Data_Folder_Is_Not_Listed_Through_A_Link()
    {
        TestListener built = Build([new SyncPath(Plugins)]);
        Link("BepInEx/plugins/Linked", OwnFolder);
        Write(OwnFolder + "/NarcoNet.Server.dll");

        Assert.Equal(["BepInEx/plugins/Linked/NarcoNet.Server.dll"], await ListedAsync(built, new SyncPath(Plugins)));
    }

    // ---- NarcoNet's own config, which names the admins and their mods -------------------------

    [Theory]
    [InlineData(ServerMods, "config.yaml")]
    [InlineData(ServerMods, "config.yml")]
    [InlineData(ServerMods, "config.json")]
    [InlineData(ServerMods, "config.jsonc")]
    [InlineData(OwnFolder + "/config.yaml", "config.yaml")]
    public async Task The_Config_Is_Neither_Served_Nor_Listed(string syncPath, string name)
    {
        TestListener built = Build([new SyncPath(syncPath)]);
        Write(OwnFolder + "/" + name);

        await AssertRefusedAsync(built, OwnFolder + "/" + name);
        Assert.DoesNotContain(OwnFolder + "/" + name, await ListedAsync(built, new SyncPath(syncPath)));
    }

    [Fact]
    public async Task Another_Mods_Config_Is_Still_Served()
    {
        TestListener built = Build([new SyncPath(ServerMods)]);
        Write(ServerMods + "/OtherMod/config.yaml");

        Assert.Equal(200, (await FetchAsync(built, ServerMods + "/OtherMod/config.yaml")).Status);
    }

    // ---- Fika's settings, which hold its API key --------------------------------------------

    [Theory]
    [InlineData(ServerMods)]
    [InlineData(FikaSettings)]
    [InlineData(FikaSettings + "/fika.jsonc")]
    public async Task Fikas_Settings_Are_Neither_Served_Nor_Listed(string syncPath)
    {
        Write(FikaSettings + "/fika.jsonc");
        TestListener built = Build([new SyncPath(syncPath)]);

        await AssertRefusedAsync(built, FikaSettings + "/fika.jsonc");
        Assert.DoesNotContain(FikaSettings + "/fika.jsonc", await ListedAsync(built, new SyncPath(syncPath)));
    }

    [Fact]
    public async Task Fikas_Settings_Are_Refused_When_The_Server_Folder_Has_Another_Name()
    {
        Write("spt/user/mods/fika-server/assets/configs/fika.jsonc");

        await AssertRefusedAsync(
            Build([new SyncPath(ServerMods)], paths: TestPaths.Aliased(_root)), FikaSettings + "/fika.jsonc");
    }

    [Fact]
    public async Task The_Rest_Of_Fikas_Server_Mod_Is_Still_Served()
    {
        Write(ServerMods + "/fika-server/FikaServer.dll");

        await AssertServedAsync(Build([new SyncPath(ServerMods)]), ServerMods + "/fika-server/FikaServer.dll");
    }

    [Fact]
    public async Task A_New_Config_Shares_No_Server_Mod()
    {
        Write(ServerMods + "/ServerMod/config.json");

        Assert.Equal(400, (await FetchAsync(
            await BuildWithDefaultConfigAsync(), ServerMods + "/ServerMod/config.json")).Status);
    }

    // ---- exclusions -------------------------------------------------------------------------

    [Theory]
    [InlineData("BepInEx/plugins/Secret/deep/file.dll")]
    [InlineData("BepInEx/plugins/Mod/run.log")]
    [InlineData("BepInEx/plugins/Mod/logs/today.txt")]
    [InlineData("bepinex/PLUGINS/secret/deep/file.dll")]
    [InlineData("BepInEx/plugins/Mod/../Secret/deep/file.dll")]
    [InlineData("BepInEx\\plugins\\Secret\\deep\\file.dll")]
    public async Task An_Excluded_File_Is_Refused(string requested)
    {
        Write("BepInEx/plugins/Secret/deep/file.dll");
        Write("BepInEx/plugins/Mod/run.log");
        Write("BepInEx/plugins/Mod/logs/today.txt");

        await AssertRefusedAsync(
            Build([new SyncPath(Plugins)], ["BepInEx/plugins/Secret", "**/*.log", "**/logs/**"]), requested);
    }

    /// <summary>Windows opens a file under names no listing shows, and an exclusion does not match those.</summary>
    [Theory]
    [InlineData("BepInEx/plugins/Mod/run.log::$DATA")]
    [InlineData("BepInEx/plugins/Mod/run.log.")]
    [InlineData("BepInEx/plugins/Mod/run.log ")]
    public async Task An_Excluded_File_Is_Refused_Under_Another_Windows_Name(string requested)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Write("BepInEx/plugins/Mod/run.log");

        await AssertRefusedAsync(Build([new SyncPath(Plugins)], ["**/*.log"]), requested);
    }

    [Fact]
    public async Task An_Excluded_Link_Is_Refused()
    {
        Write("elsewhere/file.dll");
        Link("BepInEx/plugins/Linked", "elsewhere");

        await AssertRefusedAsync(
            Build([new SyncPath(Plugins)], ["BepInEx/plugins/Linked"]), "BepInEx/plugins/Linked/file.dll");
    }

    [Fact]
    public async Task An_Exclusion_Holds_When_The_Server_Folder_Has_Another_Name()
    {
        Write("spt/user/mods/Mod/secret.json");
        Write("spt/user/mods/Mod/Mod.dll");
        TestListener built = Build(
            [new SyncPath(ServerMods)], [ServerMods + "/Mod/secret.json"], paths: TestPaths.Aliased(_root));

        await AssertRefusedAsync(built, ServerMods + "/Mod/secret.json");
        await AssertServedAsync(built, ServerMods + "/Mod/Mod.dll");
    }

    [Fact]
    public async Task Each_Profile_Is_Held_To_Its_Own_Exclusions()
    {
        Write("BepInEx/plugins/PlayerOnly.dll");
        Write("BepInEx/plugins/HeadlessOnly.dll");
        TestListener built = Build(
            [new SyncPath(Plugins)], ["BepInEx/plugins/HeadlessOnly.dll"],
            new Dictionary<string, ProfileOverride>(StringComparer.OrdinalIgnoreCase)
            {
                ["headless"] = new()
                {
                    ExclusionsToAdd = ["BepInEx/plugins/PlayerOnly.dll"],
                    ExclusionsToRemove = ["BepInEx/plugins/HeadlessOnly.dll"],
                },
            });

        await AssertServedAsync(built, "BepInEx/plugins/PlayerOnly.dll");
        await AssertRefusedAsync(built, "BepInEx/plugins/HeadlessOnly.dll");
        await AssertRefusedAsync(built, "BepInEx/plugins/PlayerOnly.dll", "headless");
        await AssertServedAsync(built, "BepInEx/plugins/HeadlessOnly.dll", profile: "headless");
    }

    // ---- what must keep working -------------------------------------------------------------

    [Fact]
    public async Task Everything_Listed_Can_Be_Fetched_Including_An_Opt_In_Path()
    {
        Write("BepInEx/plugins/Mod/Mod.dll");
        Write("BepInEx/plugins/Mod/run.log");
        Write("BepInEx/patchers/patcher.dll");
        Write(ServerMods + "/ServerMod/ServerMod.dll");
        Write(FikaSettings + "/fika.jsonc");

        // As every config written before 2.0 has it: off by default, and a player may turn it on.
        await File.WriteAllTextAsync(Path.Combine(ModPath, "config.yaml"), ConfigService.DefaultYamlConfig.Replace(
            "\nsyncPaths:", $"\nsyncPaths:\n  - path: {ServerMods}\n    enabled: false", StringComparison.Ordinal));
        TestListener built = await BuildWithDefaultConfigAsync();
        NarcoNetConfig config = await new ConfigService(
            NullLogger<ConfigService>.Instance, built.Paths).LoadConfigAsync(ModPath);
        ResolvedProfile profile = ProfileResolver.Resolve(null, config.SyncPaths, config.Exclusions, config.Profiles);

        List<string> listed =
            [.. (await built.Sync.HashModFilesAsync(config.SyncPaths, profile)).Values.SelectMany(files => files.Keys)];

        Assert.Contains(ServerMods + "/ServerMod/ServerMod.dll", listed);
        Assert.Contains("BepInEx/plugins/Mod/Mod.dll", listed);

        foreach (string path in listed)
        {
            Assert.Equal((path, 200), (path, (await FetchAsync(built, path)).Status));
        }
    }

    [Fact]
    public async Task A_File_The_Config_Names_Is_Served_Even_When_A_Pattern_Covers_It()
    {
        // The walk lists it, because exclusions filter a directory and not a file the admin named.
        Write("BepInEx/config/Mod.cfg");

        await AssertServedAsync(Build([new SyncPath("BepInEx/config/Mod.cfg")], ["**/*.cfg"]), "BepInEx/config/Mod.cfg");
    }

    [Fact]
    public async Task A_Linked_Mod_Folder_Is_Still_Served()
    {
        Write("elsewhere/file.dll");
        Link("BepInEx/plugins/Linked", "elsewhere");

        await AssertServedAsync(Build([new SyncPath(Plugins)]), "BepInEx/plugins/Linked/file.dll");
    }

    [Fact]
    public async Task Another_Mods_Data_Folder_Is_Still_Served()
    {
        Write(ServerMods + "/OtherMod/data/items.json");
        TestListener built = Build([new SyncPath(ServerMods)]);

        await AssertServedAsync(built, ServerMods + "/OtherMod/data/items.json");
        Assert.Contains(ServerMods + "/OtherMod/data/items.json", await ListedAsync(built, new SyncPath(ServerMods)));
    }

    [Fact]
    public async Task An_Out_Of_Date_Client_Can_Still_Fetch_Its_Own_Update()
    {
        string plugin = $"{Plugins}/{NarcoNetConstants.PluginDirectoryName}/NarcoNet.dll";
        Write(plugin);
        Write("BepInEx/plugins/Mod.dll");
        await File.WriteAllTextAsync(Path.Combine(ModPath, "config.yaml"),
            "syncPaths:\n  - BepInEx/plugins\nexclusions: []\n");
        TestListener built = await BuildWithDefaultConfigAsync();

        Assert.Equal((200, "content"), await FetchAsync(built, plugin, clientVersion: "1.0.0"));
        Assert.Equal(400, (await FetchAsync(built, "BepInEx/plugins/Mod.dll", clientVersion: "1.0.0")).Status);
    }

    [Fact]
    public async Task A_File_That_Is_Not_There_Is_Not_Found()
    {
        Write("BepInEx/plugins/Mod.dll");

        Assert.Equal(404, (await FetchAsync(Build([new SyncPath(Plugins)]), "BepInEx/plugins/Gone/Mod.dll")).Status);
    }
}
