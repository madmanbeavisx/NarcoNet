using System.Text;
using System.Text.Json;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Generated;
using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Server.Utilities;
using NarcoNet.Tests.Services;

using SPTarkov.Server.Core.Models.Common;

namespace NarcoNet.Tests.Integration;

/// <summary>
///     Lets a client check its key and read the limits before sending an archive that may be
///     gigabytes. The three outcomes have to be distinguishable: this server does not do uploads,
///     it does and that is the wrong key, or here are the limits.
/// </summary>
public class UploadCapabilitiesTests : IDisposable
{
    private const string ModVersion = "9.8.7";

    private readonly string _modPath = Directory.CreateTempSubdirectory("narconet-capabilities").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_modPath, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    /// <summary>Returns the listener and the key it will accept, or null when upload is off.</summary>
    private (NarcoNetHttpListener Listener, string? Key) Build(bool uploadEnabled, int maxArchiveSizeMb = 0)
    {
        var keys = new UploadKeyService(NullLogger<UploadKeyService>.Instance);
        keys.Initialize(_modPath, new UploadSettings(uploadEnabled, maxArchiveSizeMb));

        var paths = TestPaths.FromCurrentDirectory();
        var listener = new NarcoNetHttpListener(
            NullLogger<NarcoNetHttpListener>.Instance,
            new SyncService(NullLogger<SyncService>.Instance, paths),
            new MimeTypeHelper(),
            paths,
            keys,
            new UploadStagingService(NullLogger<UploadStagingService>.Instance),
            new UploadApplyService(NullLogger<UploadApplyService>.Instance, paths));

        listener.Initialize(
            new NarcoNetConfig
            {
                SyncPaths = [],
                Exclusions = [],
                Upload = new UploadSettings(uploadEnabled, maxArchiveSizeMb),
            },
            ModVersion);

        string keyFile = Path.Combine(
            _modPath, NarcoNet.Utilities.NarcoNetConstants.ServerDataDirectoryName, UploadKeyService.FileName);

        return (listener, File.Exists(keyFile) ? File.ReadAllText(keyFile).Trim() : null);
    }

    private static async Task<(int Status, string Body)> AskAsync(NarcoNetHttpListener listener, string? key)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = NarcoNetRoutes.GetUploadCapabilities;
        context.Request.Method = HttpMethods.Get;

        if (key != null)
        {
            context.Request.Headers[NarcoNetHeaders.UploadKey] = key;
        }

        using var body = new MemoryStream();
        context.Response.Body = body;

        await listener.HandleAsync(MongoId.Empty(), context);

        return (context.Response.StatusCode, Encoding.UTF8.GetString(body.ToArray()));
    }

    [Fact]
    public async Task A_Server_That_Does_Not_Do_Uploads_Says_So_Without_A_Key()
    {
        // 403 rather than 401, so an admin stops hunting for a key that would not have helped.
        (NarcoNetHttpListener listener, string? _) = Build(uploadEnabled: false);

        (int status, string body) = await AskAsync(listener, key: null);

        Assert.Equal(403, status);
        Assert.Contains("upload.enabled", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Server_That_Does_Uploads_Refuses_A_Missing_Key()
    {
        (NarcoNetHttpListener listener, string? _) = Build(uploadEnabled: true);

        (int status, string _) = await AskAsync(listener, key: null);

        Assert.Equal(401, status);
    }

    [Fact]
    public async Task A_Wrong_Key_Is_Refused_And_Told_Where_The_Right_One_Is()
    {
        (NarcoNetHttpListener listener, string? _) = Build(uploadEnabled: true);

        (int status, string body) = await AskAsync(listener, "definitely-not-the-key");

        Assert.Equal(401, status);
        Assert.Contains(UploadKeyService.FileName, body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_Right_Key_Gets_The_Limits()
    {
        (NarcoNetHttpListener listener, string? key) = Build(uploadEnabled: true, maxArchiveSizeMb: 2048);

        (int status, string body) = await AskAsync(listener, key);

        Assert.Equal(200, status);

        JsonElement served = JsonDocument.Parse(body).RootElement;
        Assert.True(served.GetProperty("Enabled").GetBoolean());
        Assert.Equal(2048L * 1024 * 1024, served.GetProperty("MaxArchiveBytes").GetInt64());
        Assert.Equal(ModVersion, served.GetProperty("ServerVersion").GetString());
    }

    [Fact]
    public async Task No_Configured_Cap_Is_Reported_As_Zero()
    {
        // Zero means "free disk is the only limit", which is what the contract says.
        (NarcoNetHttpListener listener, string? key) = Build(uploadEnabled: true);

        (int _, string body) = await AskAsync(listener, key);

        Assert.Equal(0, JsonDocument.Parse(body).RootElement.GetProperty("MaxArchiveBytes").GetInt64());
    }

    [Fact]
    public async Task The_Allowed_Roots_Are_Reported_So_A_Client_Can_Refuse_Early()
    {
        (NarcoNetHttpListener listener, string? key) = Build(uploadEnabled: true);

        (int _, string body) = await AskAsync(listener, key);

        List<string> roots =
        [
            .. JsonDocument.Parse(body).RootElement.GetProperty("AllowedRoots")
                .EnumerateArray()
                .Select(root => root.GetString()!),
        ];

        Assert.Equal(UploadRoots.Allowed, roots);
        Assert.Contains("BepInEx/plugins", roots);
        Assert.Contains("SPT_Runtime/user/mods", roots);

        // The loader is not a mod, and an archive replacing it would break every client at once.
        Assert.DoesNotContain("BepInEx/core", roots);
    }

    [Fact]
    public async Task The_Response_Carries_Every_Property_The_Contract_Declares()
    {
        (NarcoNetHttpListener listener, string? key) = Build(uploadEnabled: true);

        (int _, string body) = await AskAsync(listener, key);

        Assert.Equal(
            ["Enabled", "MaxArchiveBytes", "FreeDiskBytes", "AllowedRoots", "ServerVersion"],
            JsonDocument.Parse(body).RootElement.EnumerateObject().Select(p => p.Name).ToList());
    }
}
