using System.Text;
using System.Text.Json;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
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
///     Getting an archive off the wire and onto disk, and nothing else — what is inside it is still
///     unknown when this is done.
///
///     The order of the checks is what most of this is about. Everything that can refuse an upload
///     has to be settled before the body is read, or a client sending Expect: 100-continue learns it
///     was refused only after pushing gigabytes.
/// </summary>
public class UploadStagingTests : IDisposable
{
    private readonly string _modPath = Directory.CreateTempSubdirectory("narconet-staging").FullName;

    private string StagingRoot => Path.Combine(
        _modPath, NarcoNetConstants.ServerDataDirectoryName, UploadStagingService.StagingDirectoryName);

    public void Dispose()
    {
        try { Directory.Delete(_modPath, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private (NarcoNetHttpListener Listener, string Key) Build(int maxArchiveSizeMb = 0)
    {
        var keys = new UploadKeyService(NullLogger<UploadKeyService>.Instance);
        keys.Initialize(_modPath, new UploadSettings(true, maxArchiveSizeMb));

        var staging = new UploadStagingService(NullLogger<UploadStagingService>.Instance)
        {
            StagingRoot = StagingRoot,
        };

        var paths = TestPaths.FromCurrentDirectory();
        var listener = new NarcoNetHttpListener(
            NullLogger<NarcoNetHttpListener>.Instance,
            new SyncService(NullLogger<SyncService>.Instance, paths),
            new MimeTypeHelper(),
            paths,
            keys,
            staging);

        listener.Initialize(
            new NarcoNetConfig
            {
                SyncPaths = [],
                Exclusions = [],
                Upload = new UploadSettings(true, maxArchiveSizeMb),
            },
            "9.8.7");

        string keyFile = Path.Combine(
            _modPath, NarcoNetConstants.ServerDataDirectoryName, UploadKeyService.FileName);

        return (listener, File.ReadAllText(keyFile).Trim());
    }

    /// <summary>Records whether anything lifted the body cap, which is what a real Kestrel does.</summary>
    private sealed class BodySizeFeature : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly { get; set; }
        public long? MaxRequestBodySize { get; set; } = 30_000_000;
    }

    private async Task<(int Status, string Body, BodySizeFeature Limit)> PostAsync(
        NarcoNetHttpListener listener, string? key, string? name, byte[] payload, long? declaredLength = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = NarcoNetRoutes.UploadArchive;
        context.Request.Method = HttpMethods.Post;

        if (key != null)
        {
            context.Request.Headers[NarcoNetHeaders.UploadKey] = key;
        }

        if (name != null)
        {
            context.Request.QueryString = new QueryString($"?name={Uri.EscapeDataString(name)}");
        }

        var limit = new BodySizeFeature();
        context.Features.Set<IHttpMaxRequestBodySizeFeature>(limit);

        context.Request.Body = new MemoryStream(payload);
        context.Request.ContentLength = declaredLength ?? payload.Length;

        using var body = new MemoryStream();
        context.Response.Body = body;

        await listener.HandleAsync(MongoId.Empty(), context);

        return (context.Response.StatusCode, Encoding.UTF8.GetString(body.ToArray()), limit);
    }

    private string[] StagedDirectories() =>
        Directory.Exists(StagingRoot) ? Directory.GetDirectories(StagingRoot) : [];

    [Fact]
    public async Task An_Archive_Is_Written_To_Staging_Whole()
    {
        (NarcoNetHttpListener listener, string key) = Build();
        byte[] payload = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();

        (int status, string body, BodySizeFeature _) = await PostAsync(listener, key, "mod.zip", payload);

        Assert.Equal(202, status);

        JsonElement accepted = JsonDocument.Parse(body).RootElement;
        Assert.Equal(payload.Length, accepted.GetProperty("Bytes").GetInt64());
        Assert.Equal("mod.zip", accepted.GetProperty("Name").GetString());

        string staged = Path.Combine(Assert.Single(StagedDirectories()), "mod.zip");
        Assert.Equal(payload, await File.ReadAllBytesAsync(staged));
    }

    [Fact]
    public async Task Staging_Happens_Inside_The_Data_Folder()
    {
        // The one place never served. An archive under a sync path would be handed to clients while
        // it was still arriving.
        (NarcoNetHttpListener listener, string key) = Build();

        await PostAsync(listener, key, "mod.zip", [1, 2, 3]);

        string staged = Assert.Single(StagedDirectories());
        Assert.StartsWith(
            Path.Combine(_modPath, NarcoNetConstants.ServerDataDirectoryName),
            staged,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_Body_Cap_Is_Lifted_For_The_Request()
    {
        // Kestrel's default would cut a mod archive off at 30 MB, and SPT never raises it.
        (NarcoNetHttpListener listener, string key) = Build();

        (int _, string _, BodySizeFeature limit) = await PostAsync(listener, key, "mod.zip", [1, 2, 3]);

        Assert.Null(limit.MaxRequestBodySize);
    }

    [Fact]
    public async Task A_Wrong_Key_Is_Refused_Before_Anything_Is_Written()
    {
        (NarcoNetHttpListener listener, string _) = Build();

        (int status, string _, BodySizeFeature limit) = await PostAsync(listener, "wrong", "mod.zip", [1, 2, 3]);

        Assert.Equal(401, status);
        Assert.Empty(StagedDirectories());

        // Nothing touched the body, so a client sending Expect: 100-continue never sent one.
        Assert.NotNull(limit.MaxRequestBodySize);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("../escape.zip")]
    [InlineData("nested/mod.zip")]
    [InlineData(@"nested\mod.zip")]
    [InlineData("mod.rar")]
    [InlineData("mod")]
    public async Task A_Name_That_Is_Not_A_Bare_Archive_Is_Refused(string? name)
    {
        // It arrives from a client and is used to build a path.
        (NarcoNetHttpListener listener, string key) = Build();

        (int status, string _, BodySizeFeature _) = await PostAsync(listener, key, name, [1, 2, 3]);

        Assert.Equal(400, status);
        Assert.Empty(StagedDirectories());
    }

    [Theory]
    [InlineData("mod.zip")]
    [InlineData("mod.7z")]
    [InlineData("Mod.ZIP")]
    public async Task Both_Archive_Kinds_Are_Accepted(string name)
    {
        (NarcoNetHttpListener listener, string key) = Build();

        (int status, string _, BodySizeFeature _) = await PostAsync(listener, key, name, [1, 2, 3]);

        Assert.Equal(202, status);
    }

    [Fact]
    public async Task An_Archive_Over_The_Cap_Is_Refused_On_Its_Declared_Size()
    {
        // Refused before the body, so the client is turned away rather than uploading it all first.
        (NarcoNetHttpListener listener, string key) = Build(maxArchiveSizeMb: 1);

        (int status, string body, BodySizeFeature limit) =
            await PostAsync(listener, key, "mod.zip", [1, 2, 3], declaredLength: 5L * 1024 * 1024);

        Assert.Equal(413, status);
        Assert.Contains("limit", body, StringComparison.Ordinal);
        Assert.Empty(StagedDirectories());
        Assert.NotNull(limit.MaxRequestBodySize);
    }

    [Fact]
    public async Task An_Archive_That_Lied_About_Its_Size_Is_Stopped_Mid_Upload()
    {
        // Content-Length is whatever the client claimed, so the real count has to be enforced too.
        (NarcoNetHttpListener listener, string key) = Build(maxArchiveSizeMb: 1);
        byte[] payload = new byte[3 * 1024 * 1024];

        (int status, string _, BodySizeFeature _) =
            await PostAsync(listener, key, "mod.zip", payload, declaredLength: 1024);

        Assert.Equal(413, status);

        // And the partial file does not survive being stopped.
        Assert.Empty(StagedDirectories());
    }

    [Fact]
    public async Task A_Failed_Upload_Leaves_Nothing_Behind()
    {
        (NarcoNetHttpListener listener, string key) = Build(maxArchiveSizeMb: 1);

        await PostAsync(listener, key, "mod.zip", new byte[3 * 1024 * 1024], declaredLength: 1024);
        (int status, string _, BodySizeFeature _) = await PostAsync(listener, key, "good.zip", [1, 2, 3]);

        // The next upload works, and only its own directory is there.
        Assert.Equal(202, status);
        Assert.Single(StagedDirectories());
    }

    [Fact]
    public void A_Restart_Clears_What_A_Previous_Run_Left()
    {
        // Nothing can be in flight while the server is starting, so anything here is debris.
        Directory.CreateDirectory(Path.Combine(StagingRoot, "abandoned"));
        File.WriteAllText(Path.Combine(StagingRoot, "abandoned", "half.zip"), "partial");

        var staging = new UploadStagingService(NullLogger<UploadStagingService>.Instance)
        {
            StagingRoot = StagingRoot,
        };

        staging.SweepAbandoned();

        Assert.Empty(StagedDirectories());
    }

    [Fact]
    public async Task Two_Uploads_Get_Their_Own_Directories()
    {
        (NarcoNetHttpListener listener, string key) = Build();

        (int _, string first, BodySizeFeature _) = await PostAsync(listener, key, "mod.zip", [1]);
        (int _, string second, BodySizeFeature _) = await PostAsync(listener, key, "mod.zip", [2]);

        Assert.NotEqual(
            JsonDocument.Parse(first).RootElement.GetProperty("Id").GetString(),
            JsonDocument.Parse(second).RootElement.GetProperty("Id").GetString());

        Assert.Equal(2, StagedDirectories().Length);
    }
}
