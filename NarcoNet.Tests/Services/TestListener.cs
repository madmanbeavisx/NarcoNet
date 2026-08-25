using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Server.Utilities;
using NarcoNet.Utilities;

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
        bool initialize = true)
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
            keys, staging, apply, provenance);

        if (initialize)
        {
            listener.Initialize(
                new NarcoNetConfig
                {
                    SyncPaths = syncPaths ?? [],
                    Exclusions = exclusions ?? [],
                    Profiles = profiles ?? new Dictionary<string, ProfileOverride>(StringComparer.OrdinalIgnoreCase),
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
}
