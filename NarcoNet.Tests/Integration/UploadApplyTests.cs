using System.IO.Compression;
using System.Text;
using System.Text.Json;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Generated;
using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Server.Utilities;
using NarcoNet.Tests.Services;
using NarcoNet.Utilities;

using SPTarkov.Server.Core.Models.Common;

namespace NarcoNet.Tests.Integration;

/// <summary>
///     Installing a staged archive: the one step that changes anything outside NarcoNet's data
///     folder, and the one the admin agrees to after reading the plan.
/// </summary>
public class UploadApplyTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-apply").FullName;
    private readonly string _originalCwd = Directory.GetCurrentDirectory();
    private readonly NarcoNetHttpListener _listener;
    private readonly UploadApplyService _apply;
    private readonly string _key;

    private string ModPath => Path.Combine(_root, "SPT_Runtime", "user", "mods", "NarcoNet-Server");

    public UploadApplyTests()
    {
        Directory.CreateDirectory(ModPath);
        Directory.SetCurrentDirectory(Path.Combine(_root, "SPT_Runtime"));

        var keys = new UploadKeyService(NullLogger<UploadKeyService>.Instance);
        keys.Initialize(ModPath, new UploadSettings(true, 0));

        ServerPathService paths = TestPaths.Stock(_root);

        var staging = new UploadStagingService(NullLogger<UploadStagingService>.Instance)
        {
            StagingRoot = Path.Combine(
                ModPath, NarcoNetConstants.ServerDataDirectoryName, UploadStagingService.StagingDirectoryName),
            ModFolderRelative = "SPT_Runtime/user/mods/NarcoNet-Server",
            Exists = relative => File.Exists(paths.ResolveFullPath(relative)),
        };

        _apply = new UploadApplyService(NullLogger<UploadApplyService>.Instance, paths);

        _listener = new NarcoNetHttpListener(
            NullLogger<NarcoNetHttpListener>.Instance,
            new SyncService(NullLogger<SyncService>.Instance, paths),
            new MimeTypeHelper(),
            paths,
            keys,
            staging,
            _apply);

        _listener.Initialize(
            new NarcoNetConfig
            {
                SyncPaths = [new SyncPath("BepInEx/plugins")],
                Exclusions = [],
                Upload = new UploadSettings(true, 0),
            },
            "9.8.7");

        _key = File.ReadAllText(
            Path.Combine(ModPath, NarcoNetConstants.ServerDataDirectoryName, UploadKeyService.FileName)).Trim();
    }

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_originalCwd);
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private static byte[] Zip(params (string Path, string Content)[] files)
    {
        using var buffer = new MemoryStream();

        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string path, string content) in files)
            {
                using StreamWriter writer = new(archive.CreateEntry(path).Open());
                writer.Write(content);
            }
        }

        return buffer.ToArray();
    }

    private async Task<(int Status, JsonElement Body)> CallAsync(string route, string? query, byte[]? payload)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = route;
        context.Request.Method = HttpMethods.Post;
        context.Request.Headers[NarcoNetHeaders.UploadKey] = _key;

        if (query != null)
        {
            context.Request.QueryString = new QueryString(query);
        }

        if (payload != null)
        {
            context.Request.Body = new MemoryStream(payload);
            context.Request.ContentLength = payload.Length;
        }

        using var body = new MemoryStream();
        context.Response.Body = body;

        await _listener.HandleAsync(MongoId.Empty(), context);

        string text = Encoding.UTF8.GetString(body.ToArray());

        // A refusal is plain text, on purpose: it is for a person to read, not a client to branch on.
        bool json = context.Response.ContentType?.StartsWith("application/json", StringComparison.Ordinal) == true;

        return (context.Response.StatusCode, json && text.Length > 0
            ? JsonDocument.Parse(text).RootElement.Clone()
            : default);
    }

    private async Task<string> StageAsync(params (string Path, string Content)[] files)
    {
        (int status, JsonElement plan) =
            await CallAsync(NarcoNetRoutes.UploadArchive, "?name=mod.zip", Zip(files));

        Assert.Equal(202, status);

        return plan.GetProperty("Id").GetString()!;
    }

    private string GameFile(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    [Fact]
    public async Task Applying_Writes_The_Files_Into_The_Game_Root()
    {
        string id = await StageAsync(("BepInEx/plugins/Mod/Mod.dll", "the new mod"));

        (int status, JsonElement report) = await CallAsync(NarcoNetRoutes.ApplyUpload, $"?id={id}", null);

        Assert.Equal(200, status);
        Assert.Equal("the new mod", await File.ReadAllTextAsync(GameFile("BepInEx/plugins/Mod/Mod.dll")));
        Assert.Single(report.GetProperty("Files").EnumerateArray());
    }

    [Fact]
    public async Task Nothing_Is_Written_Until_Apply_Is_Called()
    {
        // The whole point of staging: the plan is read before anything happens.
        await StageAsync(("BepInEx/plugins/Mod/Mod.dll", "the new mod"));

        Assert.False(File.Exists(GameFile("BepInEx/plugins/Mod/Mod.dll")));
    }

    [Fact]
    public async Task An_Existing_File_Is_Replaced_And_Reported_As_Such()
    {
        Directory.CreateDirectory(GameFile("BepInEx/plugins/Mod"));
        await File.WriteAllTextAsync(GameFile("BepInEx/plugins/Mod/Mod.dll"), "the old mod");

        string id = await StageAsync(("BepInEx/plugins/Mod/Mod.dll", "the new mod"));
        (int _, JsonElement report) = await CallAsync(NarcoNetRoutes.ApplyUpload, $"?id={id}", null);

        Assert.Equal("the new mod", await File.ReadAllTextAsync(GameFile("BepInEx/plugins/Mod/Mod.dll")));
        Assert.True(report.GetProperty("Files")[0].GetProperty("Replaced").GetBoolean());
    }

    [Fact]
    public async Task Files_The_Archive_Does_Not_Mention_Are_Left_Alone()
    {
        // Merged, not swapped. A mod's own logs and a player's edited settings live in that folder.
        Directory.CreateDirectory(GameFile("BepInEx/plugins/Mod"));
        await File.WriteAllTextAsync(GameFile("BepInEx/plugins/Mod/settings.json"), "player's choice");

        string id = await StageAsync(("BepInEx/plugins/Mod/Mod.dll", "the new mod"));
        await CallAsync(NarcoNetRoutes.ApplyUpload, $"?id={id}", null);

        Assert.Equal("player's choice", await File.ReadAllTextAsync(GameFile("BepInEx/plugins/Mod/settings.json")));
    }

    [Fact]
    public async Task A_Server_Mod_Reports_That_A_Restart_Is_Needed()
    {
        string id = await StageAsync(("SPT_Runtime/user/mods/SomeMod/package.json", "{}"));

        (int _, JsonElement report) = await CallAsync(NarcoNetRoutes.ApplyUpload, $"?id={id}", null);

        Assert.True(report.GetProperty("RestartRequired").GetBoolean());
    }

    [Fact]
    public async Task A_Client_Mod_Alone_Needs_No_Restart()
    {
        string id = await StageAsync(("BepInEx/plugins/Mod/Mod.dll", "the new mod"));

        (int _, JsonElement report) = await CallAsync(NarcoNetRoutes.ApplyUpload, $"?id={id}", null);

        Assert.False(report.GetProperty("RestartRequired").GetBoolean());
    }

    [Fact]
    public async Task Applying_Clears_The_Staged_Archive()
    {
        string id = await StageAsync(("BepInEx/plugins/Mod/Mod.dll", "x"));

        await CallAsync(NarcoNetRoutes.ApplyUpload, $"?id={id}", null);
        (int again, JsonElement _) = await CallAsync(NarcoNetRoutes.ApplyUpload, $"?id={id}", null);

        // Applying twice would install the same thing again over whatever came after it.
        Assert.Equal(404, again);
    }

    [Fact]
    public async Task Discarding_Throws_The_Archive_Away()
    {
        string id = await StageAsync(("BepInEx/plugins/Mod/Mod.dll", "x"));

        (int discarded, JsonElement _) = await CallAsync(NarcoNetRoutes.DiscardUpload, $"?id={id}", null);
        (int applied, JsonElement _) = await CallAsync(NarcoNetRoutes.ApplyUpload, $"?id={id}", null);

        Assert.Equal(204, discarded);
        Assert.Equal(404, applied);
        Assert.False(File.Exists(GameFile("BepInEx/plugins/Mod/Mod.dll")));
    }

    [Fact]
    public async Task Discarding_Something_That_Was_Never_There_Is_Not_An_Error()
    {
        (int status, JsonElement _) = await CallAsync(NarcoNetRoutes.DiscardUpload, "?id=never-existed", null);

        Assert.Equal(204, status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?id=")]
    [InlineData("?id=../../etc")]
    [InlineData("?id=no-such-id")]
    public async Task Applying_Something_That_Is_Not_Staged_Is_A_404(string query)
    {
        // The id builds a path, so it is treated the same way as any other client-supplied name.
        (int status, JsonElement _) = await CallAsync(NarcoNetRoutes.ApplyUpload, query, null);

        Assert.Equal(404, status);
    }

    [Fact]
    public async Task An_Unauthorised_Apply_Changes_Nothing()
    {
        string id = await StageAsync(("BepInEx/plugins/Mod/Mod.dll", "x"));

        var context = new DefaultHttpContext();
        context.Request.Path = NarcoNetRoutes.ApplyUpload;
        context.Request.Method = HttpMethods.Post;
        context.Request.QueryString = new QueryString($"?id={id}");
        context.Request.Headers[NarcoNetHeaders.UploadKey] = "wrong";
        context.Response.Body = new MemoryStream();

        await _listener.HandleAsync(MongoId.Empty(), context);

        Assert.Equal(401, context.Response.StatusCode);
        Assert.False(File.Exists(GameFile("BepInEx/plugins/Mod/Mod.dll")));
    }

    [Fact]
    public async Task A_Client_Mod_Installed_While_The_Game_Is_Open_Says_So()
    {
        // The admin is usually a player hosting for friends, on the box they play on. Mid-session the
        // running game keeps the old copy, which looks exactly like the upload having done nothing.
        _listener.GameIsRunning = () => true;

        (int _, JsonElement plan) =
            await CallAsync(NarcoNetRoutes.UploadArchive, "?name=mod.zip",
                Zip(("BepInEx/plugins/Mod/Mod.dll", "the new mod")));

        Assert.True(plan.GetProperty("GameRunning").GetBoolean());

        (int _, JsonElement report) = await CallAsync(
            NarcoNetRoutes.ApplyUpload, $"?id={plan.GetProperty("Id").GetString()}", null);

        // Repeated on the report: on Linux every write succeeds quietly and nothing else hints at it.
        Assert.True(report.GetProperty("GameRunning").GetBoolean());
    }

    [Fact]
    public async Task A_Server_Mod_Does_Not_Warn_About_The_Game()
    {
        // The game does not hold server mods, so warning about it would be noise.
        _listener.GameIsRunning = () => true;

        (int _, JsonElement plan) =
            await CallAsync(NarcoNetRoutes.UploadArchive, "?name=mod.zip",
                Zip(("SPT_Runtime/user/mods/SomeMod/package.json", "{}")));

        Assert.False(plan.GetProperty("GameRunning").GetBoolean());
    }

    [Fact]
    public async Task Nothing_Is_Said_When_The_Game_Is_Not_Running()
    {
        _listener.GameIsRunning = () => false;

        (int _, JsonElement plan) =
            await CallAsync(NarcoNetRoutes.UploadArchive, "?name=mod.zip",
                Zip(("BepInEx/plugins/Mod/Mod.dll", "the new mod")));

        Assert.False(plan.GetProperty("GameRunning").GetBoolean());
    }

    [Fact]
    public void Looking_For_The_Game_Never_Throws()
    {
        // A container cannot see the host's processes. Unknown reads as "no warning", never an error.
        GameProcess.IsRunning();
    }

    [Fact]
    public void The_Sweep_Clears_Files_Renamed_Aside_On_A_Previous_Run()
    {
        // The other half of the rename: a file replaced while in use is cleared once nothing holds it.
        Directory.CreateDirectory(GameFile("BepInEx/plugins/Mod"));
        string aside = GameFile("BepInEx/plugins/Mod/Mod.dll") + NarcoNetConstants.OldExtension;
        File.WriteAllText(aside, "the old mod");
        File.WriteAllText(GameFile("BepInEx/plugins/Mod/Mod.dll"), "the new mod");

        _apply.SweepRenamedAside(["BepInEx/plugins"]);

        Assert.False(File.Exists(aside));
        Assert.True(File.Exists(GameFile("BepInEx/plugins/Mod/Mod.dll")));
    }

    [Fact]
    public void The_Sweep_Leaves_Real_Files_Alone()
    {
        Directory.CreateDirectory(GameFile("BepInEx/plugins/Mod"));
        File.WriteAllText(GameFile("BepInEx/plugins/Mod/Mod.dll"), "keep me");

        _apply.SweepRenamedAside(["BepInEx/plugins"]);

        Assert.True(File.Exists(GameFile("BepInEx/plugins/Mod/Mod.dll")));
    }
}
