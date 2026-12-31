using System.Text;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Generated;
using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Server.Utilities;
using NarcoNet.Utilities;

using SPTarkov.Server.Core.Models.Common;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Builds a <see cref="NarcoNetHttpListener"/> with everything it depends on.
///
///     One place, because the listener has collected a service per feature and every new one used to
///     mean editing the same four test files. The services are exposed so a test can reach past the
///     HTTP surface when that is what it is about.
/// </summary>
internal sealed class TestListener
{
    private sealed class Players(string[] ids) : IPlayerDirectory
    {
        public bool Exists(string sessionId) => ids.Contains(sessionId);
    }

    public required ServerPathService Paths { get; init; }
    public required SyncService Sync { get; init; }
    public required UploadKeyService Keys { get; init; }
    public required UploadStagingService Staging { get; init; }
    public required UploadApplyService Apply { get; init; }
    public required UploadProvenanceService Provenance { get; init; }
    public required NarcoNetHttpListener Listener { get; init; }

    /// <summary>The key this server accepts, or null when upload is off.</summary>
    public string? Key { get; private init; }

    public static implicit operator NarcoNetHttpListener(TestListener built) => built.Listener;

    /// <summary>
    ///     Everything defaults to "upload off, nothing configured", which is what a test that does not
    ///     care about uploads wants. Pass <paramref name="modPath"/> to give the upload services a
    ///     data folder to work in.
    /// </summary>
    public static TestListener Build(
        ServerPathService? paths = null,
        string? modPath = null,
        UploadSettings? upload = null,
        List<SyncPath>? syncPaths = null,
        List<string>? exclusions = null,
        Dictionary<string, ProfileOverride>? profiles = null,
        string modVersion = "9.8.7",
        bool initialize = true,
        string[]? players = null,
        List<FirstTimeRule>? firstTime = null)
    {
        paths ??= TestPaths.FromCurrentDirectory();
        upload ??= UploadSettings.Disabled;

        var keys = new UploadKeyService(NullLogger<UploadKeyService>.Instance);
        var staging = new UploadStagingService(NullLogger<UploadStagingService>.Instance);
        var provenance = new UploadProvenanceService(NullLogger<UploadProvenanceService>.Instance);
        var apply = new UploadApplyService(NullLogger<UploadApplyService>.Instance, paths);
        var sync = new SyncService(NullLogger<SyncService>.Instance, paths);

        string? key = null;

        if (modPath != null)
        {
            string data = Path.Combine(modPath, NarcoNetConstants.ServerDataDirectoryName);

            keys.Initialize(modPath, upload);

            staging.StagingRoot = Path.Combine(data, UploadStagingService.StagingDirectoryName);
            staging.ModFolderRelative = PathHelper.ToUnixPath(
                Path.GetRelativePath(paths.GameRoot, modPath)).TrimEnd('/');
            staging.Exists = relative => File.Exists(paths.ResolveFullPath(relative));

            provenance.RecordPath = Path.Combine(data, UploadProvenanceService.FileName);

            string keyFile = Path.Combine(data, UploadKeyService.FileName);
            key = File.Exists(keyFile) ? File.ReadAllText(keyFile).Trim() : null;
        }

        var listener = new NarcoNetHttpListener(
            NullLogger<NarcoNetHttpListener>.Instance, sync, new MimeTypeHelper(), paths,
            keys, staging, apply, provenance,
            new PlayerGroups(new Players(players ?? []), new FikaAdminList(NullLogger<FikaAdminList>.Instance, paths)),
            new ServerIdentity(NullLogger<ServerIdentity>.Instance, paths),
            new SettingsFile(NullLogger<SettingsFile>.Instance, paths));

        if (initialize)
        {
            listener.Initialize(
                new NarcoNetConfig
                {
                    SyncPaths = syncPaths ?? [],
                    Exclusions = exclusions ?? [],
                    Profiles = profiles ?? new Dictionary<string, ProfileOverride>(StringComparer.OrdinalIgnoreCase),
                    ProfileOrder = [.. profiles?.Keys ?? Enumerable.Empty<string>()],
                    FirstTime = firstTime ?? [],
                    Upload = upload,
                },
                modVersion);
        }

        return new TestListener
        {
            Paths = paths,
            Sync = sync,
            Keys = keys,
            Staging = staging,
            Apply = apply,
            Provenance = provenance,
            Listener = listener,
            Key = key,
        };
    }

    /// <summary>One GET, as a given player and profile. The client version is current unless stated.</summary>
    public async Task<TestResponse> GetAsync(
        string path, string? player = null, string? profile = null, string clientVersion = "99.0.0")
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = path;
        context.Request.Headers[NarcoNetHeaders.ClientVersion] = clientVersion;

        if (profile != null)
        {
            context.Request.Headers[NarcoNetHeaders.Profile] = profile;
        }

        using var body = new MemoryStream();
        context.Response.Body = body;

        await Listener.HandleAsync(player == null ? MongoId.Empty() : new MongoId(player), context);

        return new TestResponse(
            context.Response.StatusCode,
            Encoding.UTF8.GetString(body.ToArray()),
            context.Response.Headers.ToDictionary(
                header => header.Key, header => header.Value.ToString(), StringComparer.OrdinalIgnoreCase));
    }
}

internal sealed record TestResponse(int Status, string Body, Dictionary<string, string> Headers);
