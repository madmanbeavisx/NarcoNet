using System.IO.Compression;
using System.Text;
using System.Text.Json;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Generated;
using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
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
        TestListener built = TestListener.Build(
            modPath: _modPath, upload: new UploadSettings(true, maxArchiveSizeMb));

        return (built.Listener, built.Key!);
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

    /// <summary>A real zip, because inspection opens what arrives rather than trusting the name.</summary>
    private static byte[] Zip(params string[] paths)
    {
        using var buffer = new MemoryStream();

        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (string path in paths)
            {
                using StreamWriter writer = new(archive.CreateEntry(path).Open());
                writer.Write("content of " + path);
            }
        }

        return buffer.ToArray();
    }

    private static byte[] ModZip() => Zip("BepInEx/plugins/SomeMod/SomeMod.dll");

    /// <summary>
    ///     A zip whose entries claim to be assemblies and are enormous.
    ///
    ///     Zeroes deflate to almost nothing, so this is a few kilobytes on disk that becomes whatever
    ///     is asked for once read. It exists to be *not* read.
    /// </summary>
    private static byte[] CompressibleZip(int entries, int each)
    {
        using var buffer = new MemoryStream();

        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            byte[] payload = new byte[each];

            for (var index = 0; index < entries; index++)
            {
                using Stream entry = archive.CreateEntry($"BepInEx/plugins/Bomb/{index}.dll").Open();
                entry.Write(payload, 0, payload.Length);
            }
        }

        return buffer.ToArray();
    }

    /// <summary>Committed rather than generated: 7z cannot be written by anything in this tree.</summary>
    private static byte[] SevenZipSample()
    {
        string root = AppContext.BaseDirectory;
        for (int up = 0; up < 8 && root.Length > 0; up++)
        {
            string candidate = Path.Combine(root, "testdata", "upload-sample.7z");
            if (File.Exists(candidate))
            {
                return File.ReadAllBytes(candidate);
            }

            root = Path.GetDirectoryName(root) ?? string.Empty;
        }

        throw new FileNotFoundException("testdata/upload-sample.7z was not found above the test output.");
    }

    private string[] StagedDirectories() =>
        Directory.Exists(StagingRoot) ? Directory.GetDirectories(StagingRoot) : [];

    [Fact]
    public async Task An_Archive_Is_Written_To_Staging_Whole()
    {
        (NarcoNetHttpListener listener, string key) = Build();
        byte[] payload = ModZip();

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

        await PostAsync(listener, key, "mod.zip", ModZip());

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

        (int _, string _, BodySizeFeature limit) = await PostAsync(listener, key, "mod.zip", ModZip());

        Assert.Null(limit.MaxRequestBodySize);
    }

    [Fact]
    public async Task A_Wrong_Key_Is_Refused_Before_Anything_Is_Written()
    {
        (NarcoNetHttpListener listener, string _) = Build();

        (int status, string _, BodySizeFeature limit) = await PostAsync(listener, "wrong", "mod.zip", ModZip());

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

        (int status, string _, BodySizeFeature _) = await PostAsync(listener, key, name, ModZip());

        Assert.Equal(400, status);
        Assert.Empty(StagedDirectories());
    }

    [Theory]
    [InlineData("mod.zip")]
    [InlineData("Mod.ZIP")]
    public async Task A_Zip_Is_Accepted_However_Its_Extension_Is_Spelled(string name)
    {
        (NarcoNetHttpListener listener, string key) = Build();

        (int status, string _, BodySizeFeature _) = await PostAsync(listener, key, name, ModZip());

        Assert.Equal(202, status);
    }

    [Fact]
    public async Task A_7z_Is_Read_As_Well_As_A_Zip()
    {
        (NarcoNetHttpListener listener, string key) = Build();

        (int status, string body, BodySizeFeature _) =
            await PostAsync(listener, key, "mod.7z", SevenZipSample());

        Assert.Equal(202, status);

        // The fixture holds two files under one folder; the folder entries are not files.
        JsonElement plan = JsonDocument.Parse(body).RootElement;
        Assert.Equal(2, plan.GetProperty("Files").GetArrayLength());
        Assert.Equal(["BepInEx/plugins"], plan.GetProperty("Roots").EnumerateArray().Select(r => r.GetString()).ToList());
    }

    [Fact]
    public async Task Something_That_Is_Not_An_Archive_Is_Refused()
    {
        // The name says zip; the bytes do not.
        (NarcoNetHttpListener listener, string key) = Build();

        (int status, string _, BodySizeFeature _) =
            await PostAsync(listener, key, "mod.zip", [1, 2, 3, 4, 5]);

        Assert.Equal(400, status);
        Assert.Empty(StagedDirectories());
    }

    [Fact]
    public async Task An_Archive_That_Climbs_Out_Of_The_Game_Root_Is_Refused_And_Discarded()
    {
        (NarcoNetHttpListener listener, string key) = Build();

        (int status, string body, BodySizeFeature _) = await PostAsync(
            listener, key, "evil.zip", Zip("BepInEx/plugins/../../../etc/cron.d/pwn"));

        Assert.Equal(422, status);
        Assert.Contains("evil.zip", body, StringComparison.Ordinal);

        // Refused means gone: a rejected archive does not sit in staging waiting to be applied.
        Assert.Empty(StagedDirectories());
    }

    [Fact]
    public async Task The_Plan_Says_What_Would_Be_Written_And_Whether_It_Is_Served()
    {
        (NarcoNetHttpListener listener, string key) = Build();

        (int _, string body, BodySizeFeature _) = await PostAsync(
            listener, key, "servermod.zip", Zip("SPT_Runtime/user/mods/SomeMod/SomeMod.dll"));

        JsonElement plan = JsonDocument.Parse(body).RootElement;

        // A server mod: SPT has already loaded the ones it runs.
        Assert.True(plan.GetProperty("RestartRequired").GetBoolean());

        // And this listener has no sync paths, so nothing it writes would reach a client.
        Assert.Equal(1, plan.GetProperty("UnservedRoots").GetArrayLength());

        JsonElement file = plan.GetProperty("Files")[0];
        Assert.Equal("SPT_Runtime/user/mods/SomeMod/SomeMod.dll", file.GetProperty("Path").GetString());
        Assert.False(file.GetProperty("Replaces").GetBoolean());
    }

    [Fact]
    public async Task An_Archive_Over_The_Cap_Is_Refused_On_Its_Declared_Size()
    {
        // Refused before the body, so the client is turned away rather than uploading it all first.
        (NarcoNetHttpListener listener, string key) = Build(maxArchiveSizeMb: 1);

        (int status, string body, BodySizeFeature limit) =
            await PostAsync(listener, key, "mod.zip", ModZip(), declaredLength: 5L * 1024 * 1024);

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
        (int status, string _, BodySizeFeature _) = await PostAsync(listener, key, "good.zip", ModZip());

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

        (int _, string first, BodySizeFeature _) = await PostAsync(listener, key, "mod.zip", ModZip());
        (int _, string second, BodySizeFeature _) = await PostAsync(listener, key, "mod.zip", ModZip());

        Assert.NotEqual(
            JsonDocument.Parse(first).RootElement.GetProperty("Id").GetString(),
            JsonDocument.Parse(second).RootElement.GetProperty("Id").GetString());

        Assert.Equal(2, StagedDirectories().Length);
    }

    [Fact]
    public async Task A_Bomb_Is_Refused_Before_Anything_Reads_It()
    {
        // 512 MiB of zeroes compresses to a few hundred kilobytes. The inspection refuses it on the
        // entry listing, so the compatibility check — which reads assemblies into memory — is never
        // reached with it. That ordering is the guard: the reading step sits behind the refusing one.
        (NarcoNetHttpListener listener, string key) = Build();

        (int status, string body, BodySizeFeature _) =
            await PostAsync(listener, key, "bomb.zip", CompressibleZip(1, 512 * 1024 * 1024));

        Assert.Equal(422, status);
        Assert.Contains("refused", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Many_Middling_Entries_Are_Refused_Too()
    {
        // The same attack spread out, so no single entry is remarkable. Still refused, and still
        // before the compatibility read.
        (NarcoNetHttpListener listener, string key) = Build();

        (int status, string _, BodySizeFeature _) =
            await PostAsync(listener, key, "bomb.zip", CompressibleZip(40, 32 * 1024 * 1024));

        Assert.Equal(422, status);
    }

    [Fact]
    public async Task An_Ordinary_Mod_Is_Still_Checked_For_Compatibility()
    {
        // The bounds must not make every upload inconclusive, or the check stops meaning anything.
        (NarcoNetHttpListener listener, string key) = Build();

        (int status, string body, BodySizeFeature _) = await PostAsync(listener, key, "mod.zip", ModZip());

        Assert.Equal(202, status);
        Assert.True(JsonDocument.Parse(body).RootElement.TryGetProperty("Incompatible", out JsonElement _));
    }
}
