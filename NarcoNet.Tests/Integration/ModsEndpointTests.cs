using System.Text;
using System.Text.Json;

using Microsoft.AspNetCore.Http;

using NarcoNet.Server.Generated;
using NarcoNet.Tests.Services;
using NarcoNet.Utilities;

using SPTarkov.Server.Core.Models.Common;

namespace NarcoNet.Tests.Integration;

/// <summary>
///     What is installed, as a person would read it.
///
///     Built from the same listing clients sync against, so the interesting thing is that it can only
///     describe what this server actually serves — and that it says which of what it claims is known
///     rather than worked out.
/// </summary>
public class ModsEndpointTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-mods").FullName;
    private readonly string _originalCwd = Directory.GetCurrentDirectory();

    private string ModPath => Path.Combine(_root, "SPT_Runtime", "user", "mods", "NarcoNet-Server");

    public ModsEndpointTests()
    {
        Directory.CreateDirectory(ModPath);
        Directory.SetCurrentDirectory(Path.Combine(_root, "SPT_Runtime"));
    }

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_originalCwd);
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private string Write(string relative, string content)
    {
        string full = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);

        return relative;
    }

    private string CopyPlugin(string relative) => CopyFixture("sample-plugin.dll", relative);

    private string CopyServerMod(string relative) => CopyFixture("sample-server-mod.dll", relative);

    private string CopyFixture(string name, string relative)
    {
        string directory = AppContext.BaseDirectory;
        string? fixture = null;

        for (int up = 0; up < 8 && directory.Length > 0 && fixture == null; up++)
        {
            string candidate = Path.Combine(directory, "testdata", name);
            fixture = File.Exists(candidate) ? candidate : null;
            directory = Path.GetDirectoryName(directory) ?? string.Empty;
        }

        string full = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.Copy(fixture!, full, overwrite: true);

        return relative;
    }

    private TestListener Build(params string[] syncPaths) =>
        TestListener.Build(
            paths: TestPaths.Stock(_root),
            modPath: ModPath,
            syncPaths: [.. syncPaths.Select(path => new SyncPath(path))]);

    private static async Task<JsonElement> ModsAsync(TestListener built)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = NarcoNetRoutes.GetMods;
        context.Request.Method = HttpMethods.Get;

        using var body = new MemoryStream();
        context.Response.Body = body;

        await built.Listener.HandleAsync(MongoId.Empty(), context);

        Assert.Equal(200, context.Response.StatusCode);

        return JsonDocument.Parse(Encoding.UTF8.GetString(body.ToArray()))
            .RootElement.GetProperty("Mods").Clone();
    }

    private static JsonElement Named(JsonElement mods, string name) =>
        mods.EnumerateArray().Single(mod => mod.GetProperty("Name").GetString() == name);

    [Fact]
    public async Task A_Plugin_Is_Listed_With_The_Version_The_Game_Would_Read()
    {
        CopyPlugin("BepInEx/plugins/some-folder/whatever.dll");

        JsonElement mods = await ModsAsync(Build("BepInEx/plugins"));

        // Named by its attribute, not by the folder or the file.
        JsonElement mod = Named(mods, "Enemy Markers");
        Assert.Equal("1.4.0", mod.GetProperty("ClientVersion").GetString());
        Assert.Equal("client", mod.GetProperty("Kind").GetString());

        // The file it was read from travels with it, so the window can say where the number is from
        // rather than asking a reader to take "client" on faith.
        Assert.Equal(
            "BepInEx/plugins/some-folder/whatever.dll",
            mod.GetProperty("ClientVersionPath").GetString());
    }

    [Fact]
    public async Task A_Server_Mod_Is_Listed_From_What_It_Declares()
    {
        // What SPT loads and reports: the IModMetadata the mod declares.
        CopyServerMod("SPT_Runtime/user/mods/sample/sample.dll");

        JsonElement mods = await ModsAsync(Build("SPT_Runtime/user/mods"));

        JsonElement mod = Named(mods, "Sample Server Mod");
        Assert.Equal("2.3.1", mod.GetProperty("ServerVersion").GetString());
        Assert.Equal("server", mod.GetProperty("Kind").GetString());
        Assert.True(mod.GetProperty("ClientVersion").ValueKind == JsonValueKind.Null);

        Assert.Equal(
            "SPT_Runtime/user/mods/sample/sample.dll",
            mod.GetProperty("ServerVersionPath").GetString());

        // Nothing to point at on the side that states nothing.
        Assert.Equal(JsonValueKind.Null, mod.GetProperty("ClientVersionPath").ValueKind);
    }

    [Fact]
    public async Task Sizes_Are_Reported_Even_Though_The_Sync_Wire_Has_None()
    {
        Write("BepInEx/plugins/Mod/data.json", new string('x', 512));

        JsonElement mods = await ModsAsync(Build("BepInEx/plugins"));

        Assert.Equal(512, Named(mods, "Mod").GetProperty("Size").GetInt64());
        Assert.Equal(512, Named(mods, "Mod").GetProperty("Files")[0].GetProperty("Size").GetInt64());
    }

    [Fact]
    public async Task A_Mod_Nobody_Recorded_Is_Marked_As_Worked_Out()
    {
        // Copied in by hand, so the grouping is inference and says so.
        CopyPlugin("BepInEx/plugins/Mod/Mod.dll");

        JsonElement mods = await ModsAsync(Build("BepInEx/plugins"));

        Assert.Equal("inferred", Named(mods, "Enemy Markers").GetProperty("Attribution").GetString());
    }

    [Fact]
    public async Task What_NarcoNet_Installed_Is_Marked_As_Known()
    {
        TestListener built = Build("BepInEx/plugins");
        string installed = CopyPlugin("BepInEx/plugins/Mod/Mod.dll");

        built.Provenance.RecordUpload([installed], "some-mod.zip", built.Paths.ResolveFullPath);

        JsonElement mods = await ModsAsync(built);

        Assert.Equal("recorded", Named(mods, "Enemy Markers").GetProperty("Attribution").GetString());
    }

    [Fact]
    public async Task Only_What_The_Server_Actually_Serves_Is_Listed()
    {
        // A file outside every sync path is not something a client could receive, so listing it would
        // be describing a different server than the one anyone talks to.
        CopyPlugin("BepInEx/plugins/Served/Served.dll");
        Write("BepInEx/patchers/NotServed/NotServed.txt", "x");

        JsonElement mods = await ModsAsync(Build("BepInEx/plugins"));

        Assert.DoesNotContain(mods.EnumerateArray(), mod => mod.GetProperty("Name").GetString() == "NotServed");
    }

    [Fact]
    public async Task Files_Belonging_To_No_Mod_Are_Gathered_Rather_Than_Hidden()
    {
        Write("BepInEx/config/SomeMod.cfg", "x");

        JsonElement mods = await ModsAsync(Build("BepInEx/config"));

        JsonElement other = Named(mods, "Other synced files");
        Assert.Equal("unattributed", other.GetProperty("Kind").GetString());
        Assert.Single(other.GetProperty("Files").EnumerateArray());
    }

    [Fact]
    public async Task Every_Mod_Carries_What_The_Contract_Promises()
    {
        CopyPlugin("BepInEx/plugins/Mod/Mod.dll");

        foreach (JsonElement mod in (await ModsAsync(Build("BepInEx/plugins"))).EnumerateArray())
        {
            foreach (string property in
                     (string[])
                     [
                         "Id", "Name", "ClientVersion", "ClientVersionPath", "ServerVersion",
                         "ServerVersionPath", "Kind", "Attribution", "Size", "Files",
                     ])
            {
                Assert.True(mod.TryGetProperty(property, out JsonElement _), $"missing '{property}'");
            }
        }
    }

    [Fact]
    public async Task An_Empty_Server_Lists_Nothing_Rather_Than_Failing()
    {
        Assert.Empty((await ModsAsync(Build("BepInEx/plugins"))).EnumerateArray());
    }

    [Fact]
    public async Task Anyone_May_Ask_Without_A_Key()
    {
        // Anonymous like the rest of the contract: it says what a client would receive anyway.
        CopyPlugin("BepInEx/plugins/Mod/Mod.dll");

        JsonElement mods = await ModsAsync(Build("BepInEx/plugins"));

        Assert.NotEmpty(mods.EnumerateArray());
    }
}
