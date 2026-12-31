using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

using NarcoNet.Server.Generated;
using NarcoNet.Server.Models;
using NarcoNet.Server.Utilities;
using NarcoNet.Utilities;
using NarcoNet.Utilities.Settings;

using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;

namespace NarcoNet.Server.Services;

/// <summary>
///     NarcoNet's half of the HTTP contract.
///
///     Routing, query parsing, serialisation and the error envelope come from
///     <see cref="NarcoNetApiBase"/>, generated from openapi/narconet.yaml. What is left here is the
///     behaviour.
/// </summary>
[Injectable(InjectionType = InjectionType.Singleton, TypePriority = OnLoadOrder.Preload + 1)]
public class NarcoNetHttpListener(
    ILogger<NarcoNetHttpListener> logger,
    SyncService syncService,
    MimeTypeHelper mimeTypeHelper,
    ServerPathService paths,
    UploadKeyService uploadKeys,
    UploadStagingService uploadStaging,
    UploadApplyService uploadApply,
    UploadProvenanceService uploadProvenance,
    PlayerGroups playerGroups,
    ServerIdentity serverIdentity,
    SettingsFile settingsFile)
    : NarcoNetApiBase
{
    /// <summary>The JSON form of the contract, embedded at build time.</summary>
    private const string OpenApiResourceName = "NarcoNet.Server.Generated.narconet.openapi.json";

    private NarcoNetConfig? _config;
    private volatile bool _isInitialized;
    private string? _modVersion;

    /// <summary>Rendered once and reused; the contract does not change while the server runs.</summary>
    private string? _openApiDocument;

    /// <summary>Profiles already logged once, so a busy server does not repeat itself per request.</summary>
    private readonly HashSet<(string Name, ProfileOutcome Outcome)> _announcedProfiles = [];

    /// <summary>Client versions already reported as out of date, so one stale client says it once.</summary>
    private readonly HashSet<string> _announcedOldClients = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Settings files already reported as no longer compared as a whole.</summary>
    private readonly HashSet<string> _announcedSettingsFiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether any path is still under 'enabled: auto', so the common config costs nothing.</summary>
    private bool _hasAutoPaths;

    /// <summary>Last state announced per 'auto' path, so a busy server speaks only when it changes.</summary>
    private readonly ConcurrentDictionary<string, bool> _announcedAutoPaths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     What this client may be shown.
    ///
    ///     A client below <see cref="NarcoNetConstants.MinimumCompatibleClient"/> reads the response
    ///     differently than the server means it — one from before profiles cannot say it is a Fika
    ///     headless, so it takes the player mod set and stops being able to host raids. It is served
    ///     NarcoNet's own plugin folder and nothing else, so the only move available to it is to
    ///     update itself and restart, after which it comes back speaking the current rules.
    ///
    ///     Applied to sync paths, hashes and fetch alike. Narrowing only what is advertised would
    ///     leave the old client able to download anything it still remembered from a previous run.
    /// </summary>
    private ResolvedProfile GateOutOfDateClient(HttpContext context, ResolvedProfile profile)
    {
        string reported = context.Request.Headers.TryGetValue(NarcoNetHeaders.ClientVersion, out StringValues raw)
            ? raw.ToString()
            : string.Empty;

        if (!ClientCompatibility.IsTooOld(reported))
        {
            return profile;
        }

        if (_config!.SelfUpdatePath is not { } selfUpdate)
        {
            // Nothing to update the client with, so gating would only strand it. ConfigService has
            // already said why at startup.
            return profile with { HoldsBackFirstTimeFiles = true };
        }

        AnnounceOldClient(reported);

        // Exclusions are carried over untouched: they still have to keep the walk out of whatever
        // the admin excluded inside the plugin folder. The cache key is the profile's, unchanged —
        // entries are per sync path and filtered to what was asked for, so a gated client and a
        // current one on the same profile share safely. Unknown, because a listing this short would
        // otherwise read as "you are no longer in the group".
        return profile with { SyncPaths = [selfUpdate], PlayerKnown = false };
    }

    private void AnnounceOldClient(string reported)
    {
        bool firstTime;
        lock (_announcedOldClients)
        {
            firstTime = _announcedOldClients.Add(reported);
        }

        if (!firstTime)
        {
            return;
        }

        logger.LogWarning(
            "NarcoNet: a client reports version '{Reported}', older than the {Minimum} this server needs. "
            + "Serving it the NarcoNet plugin and nothing else so it updates itself and restarts; it will sync "
            + "mods on its next start.",
            string.IsNullOrWhiteSpace(reported) ? "unknown" : reported,
            NarcoNetConstants.MinimumCompatibleClient);
    }

    public void Initialize(NarcoNetConfig config, string modVersion)
    {
        logger.LogDebug("HttpListener.Initialize() called with version {Version}", modVersion);
        // Exclusions are matched against on-disk paths, so this server's own mapping always applies.
        _config = config with { ToDiskPath = config.ToDiskPath ?? paths.ToDisk };
        _modVersion = modVersion;
        _hasAutoPaths = config.SyncPaths.Any(syncPath => syncPath.Auto)
                        || config.Profiles.Values.Any(profile => profile.SyncPathsToAdd.Any(syncPath => syncPath.Auto));
        _isInitialized = true;
        logger.LogDebug("HttpListener initialized successfully (_isInitialized={IsInit})", _isInitialized);
    }

    /// <inheritdoc />
    protected override string? NotReadyReason()
    {
        if (_isInitialized && _config != null)
        {
            return null;
        }

        var reason = $"NarcoNet: Not initialized (_isInitialized={_isInitialized}, _config={(_config == null ? "null" : "not null")})";
        logger.LogWarning(reason);
        return reason;
    }

    /// <inheritdoc />
    protected override void OnUnhandledException(HttpContext context, Exception exception)
    {
        logger.LogError(exception, "Error handling request [{Method} {Path}]",
            context.Request.Method, context.Request.Path);
    }

    /// <summary>
    ///     Work out which profile this request belongs to, and report it once per distinct profile so
    ///     an admin can confirm from the server log that a headless really did get its profile —
    ///     otherwise a typo in a container's environment is invisible.
    /// </summary>
    protected override ResolvedProfile ResolveRequestProfile(MongoId sessionId, HttpContext context)
    {
        string requested = context.Request.Headers.TryGetValue(NarcoNetHeaders.Profile, out StringValues raw)
            ? raw.ToString()
            : string.Empty;

        PlayerIdentity player = playerGroups.Identify(sessionId.ToString(), _config!);
        ResolvedProfile profile = ProfileResolver.Resolve(requested, player, _config!);

        profile = ResolveAutoPaths(profile);
        profile = ApplySettings(profile);

        // Narrowed here rather than per endpoint, because this is the one place that both sees the
        // request and decides what the client may have — and every endpoint reads SyncPaths off the
        // resolved profile, fetch included. Narrowing only the advertised list would leave an old
        // client able to download anything it remembered from a previous run.
        profile = GateOutOfDateClient(context, profile);

        context.Response.Headers[NarcoNetHeaders.PlayerIdentity] = profile.PlayerKnown ? "known" : "unknown";
        context.Response.Headers[NarcoNetHeaders.ServerId] = serverIdentity.Id;

        bool firstTime;
        lock (_announcedProfiles)
        {
            firstTime = _announcedProfiles.Add((profile.Name.ToLowerInvariant(), profile.Outcome));
        }

        if (!firstTime)
        {
            return profile;
        }

        AnnounceProfile(profile);
        return profile;
    }

    private ResolvedProfile ApplySettings(ResolvedProfile profile)
    {
        ResolvedProfile applied =
            ProfileResolver.WithSettings(profile, settingsFile.Current((IReadOnlyCollection<string>)_config!.Profiles.Keys));

        foreach (string file in applied.Settings is { } rules ? ProfileResolver.FilesWithValues(rules) : [])
        {
            if (profile.SyncPaths.Exists(syncPath => SyncPathReaches(syncPath, file)))
            {
                AnnounceSettingsFile(file);
            }
        }

        return applied;
    }

    private static bool SyncPathReaches(SyncPath syncPath, string file) =>
        (file + "/").StartsWith(PathHelper.ToUnixPath(syncPath.Path).TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);

    private void AnnounceSettingsFile(string file)
    {
        lock (_announcedSettingsFiles)
        {
            if (!_announcedSettingsFiles.Add(file))
            {
                return;
            }
        }

        logger.LogInformation(
            "NarcoNet: '{File}' has rules in {SettingsFile} and is inside a sync path. The rules win: the file "
            + "is no longer sent as a whole, and players keep their other settings in it.",
            file, SettingsFile.FileName);
    }

    /// <summary>
    ///     Answer 'enabled: auto' from what is on disk right now, rather than from what was there
    ///     when the server started.
    ///
    ///     An admin who installs the mod — or uploads it through NarcoNet, which lands files in
    ///     exactly these places — would otherwise have to restart the server before the path came
    ///     alive. The hash cache expires on its own, so the files follow within its window.
    ///
    ///     Only paths the config left as <c>Auto</c> reach here. One this server has served before is
    ///     a plain enabled path by then, and stays on whatever disk says.
    /// </summary>
    private ResolvedProfile ResolveAutoPaths(ResolvedProfile profile)
    {
        if (!_hasAutoPaths)
        {
            return profile;
        }

        var resolved = new List<SyncPath>(profile.SyncPaths.Count);

        foreach (SyncPath syncPath in profile.SyncPaths)
        {
            if (!syncPath.Auto)
            {
                resolved.Add(syncPath);
                continue;
            }

            string fullPath = paths.ResolveFullPath(syncPath.Path);
            bool present = File.Exists(fullPath) || Directory.Exists(fullPath);

            AnnounceAutoPath(syncPath.Path, present);
            resolved.Add(syncPath with { Enabled = present });
        }

        return profile with { SyncPaths = resolved };
    }

    private void AnnounceAutoPath(string path, bool present)
    {
        if (_announcedAutoPaths.TryGetValue(path, out bool announced) && announced == present)
        {
            return;
        }

        _announcedAutoPaths[path] = present;

        logger.LogInformation(
            present
                ? "NarcoNet: '{Path}' is now on disk, so its 'enabled: auto' path is being served."
                : "NarcoNet: '{Path}' is not on disk, so its 'enabled: auto' path is not being served.",
            path);
    }

    private void AnnounceProfile(ResolvedProfile profile)
    {
        switch (profile.Outcome)
        {
            case ProfileOutcome.Applied:
                logger.LogInformation(
                    "NarcoNet: a client gets profile '{Profile}' — serving {PathCount} sync path(s) and {ExclusionCount} exclusion(s).",
                    profile.Name, profile.SyncPaths.Count, profile.Exclusions.Count);
                foreach (string unmatched in profile.UnmatchedRemovals)
                {
                    logger.LogWarning(
                        "NarcoNet: profile '{Profile}' asks to remove something that is not there — {Entry}. Check for a typo; the removal did nothing.",
                        profile.Name, unmatched);
                }
                break;

            case ProfileOutcome.UnknownFallback when _config!.Profiles.Count == 0:
                // No profiles at all, either because this config predates them or because the section
                // was emptied. A raid host asking for 'headless' refuses to sync rather than take a
                // player's mod list, so say what has to be added.
                logger.LogWarning(
                    "NarcoNet: a client asked to sync as profile '{Profile}', but this config defines no profiles, " +
                    "so it is being served the same files as every other client. A Fika headless refuses to sync in " +
                    "this state, because those files include mods that stop it hosting raids. Add a 'profiles:' " +
                    "section to config.yaml — a config generated by this version ships one for '{ProfileName}' that " +
                    "you can copy.",
                    profile.Name, profile.Name);
                break;

            case ProfileOutcome.UnknownFallback
                when _config!.Profiles.TryGetValue(profile.Name, out ProfileOverride? group) && group.IsGroup:
                logger.LogWarning(
                    "NarcoNet: a client asked for profile '{Profile}' without being in that group, so it gets what "
                    + "every other client gets. The server decides who is in a group, by 'members' and 'fikaAdmins'.",
                    profile.Name);
                break;

            case ProfileOutcome.UnknownFallback:
                logger.LogWarning(
                    "NarcoNet: a client requested profile '{Profile}', which is not defined in the config. " +
                    "Serving the base configuration instead — this client will sync as an ordinary player client. " +
                    "Defined profiles: {Known}",
                    profile.Name, string.Join(", ", _config!.Profiles.Keys));
                break;

            case ProfileOutcome.Base:
            default:
                // The overwhelmingly common case; nothing worth saying.
                break;
        }
    }

    /// <inheritdoc />
    protected override Task<string> GetVersionAsync(ResolvedProfile profile, CancellationToken cancellationToken)
    {
        return Task.FromResult(_modVersion ?? string.Empty);
    }

    /// <inheritdoc />
    protected override Task<string> GetSptVersionAsync(ResolvedProfile profile, CancellationToken cancellationToken)
    {
        // Empty rather than a guess when the running server will not say: a client reads that as
        // "cannot judge", which is the truth, where a made-up number would read as a verdict.
        return Task.FromResult(uploadStaging.RunningSptVersion()?.ToString() ?? string.Empty);
    }

    /// <inheritdoc />
    protected override Task<string> GetPathCasingAsync(ResolvedProfile profile, CancellationToken cancellationToken)
    {
        // The same fact the refusal is made from, so a client checking ahead of an upload and this
        // server refusing one cannot disagree about whether casing matters here.
        return Task.FromResult(ArchiveInspection.CaseSensitivePaths ? "sensitive" : "insensitive");
    }

    /// <inheritdoc />
    protected override Task<IReadOnlyList<string>> GetUploadRootsAsync(ResolvedProfile profile, CancellationToken cancellationToken)
    {
        // The same list the refusal is made from, so a client checking ahead of an upload and the
        // server refusing one cannot disagree about where files may go.
        return Task.FromResult<IReadOnlyList<string>>(UploadRoots.Allowed);
    }

    /// <inheritdoc />
    protected override Task<IReadOnlyList<string>> GetProfilesAsync(ResolvedProfile profile, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> names =
            _config!.Profiles.Where(entry => !entry.Value.IsGroup).Select(entry => entry.Key)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();

        return Task.FromResult(names);
    }

    /// <inheritdoc />
    protected override Task<IReadOnlyList<SyncPathDto>> GetSyncPathsAsync(ResolvedProfile profile, CancellationToken cancellationToken)
    {
        IReadOnlyList<SyncPathDto> syncPaths = profile.SyncPaths
            .Select(syncPath => new SyncPathDto(
                syncPath.Name,
                PathHelper.ToUnixPath(syncPath.Path),
                syncPath.Enabled,
                syncPath.Optional,
                syncPath.Retired,
                syncPath.Enforced,
                syncPath.Silent,
                syncPath.RestartRequired))
            .ToList();

        return Task.FromResult(syncPaths);
    }

    /// <inheritdoc />
    protected override Task<IReadOnlyList<string>> GetExclusionsAsync(ResolvedProfile profile, CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyList<string>>(profile.Exclusions);
    }

    /// <inheritdoc />
    protected override async Task GetSettingsAsync(HttpContext context, ResolvedProfile profile, CancellationToken cancellationToken)
    {
        SettingRules? rules = profile.PlayerKnown && !profile.HoldsBackFirstTimeFiles ? profile.Settings : null;

        context.Response.Headers[NarcoNetHeaders.Settings] = rules is null ? "unknown" : "known";
        context.Response.ContentType = "application/json";
        context.Response.StatusCode = 200;
        await context.Response.WriteAsync((rules ?? SettingRules.Empty).Write(), cancellationToken);
    }

    /// <inheritdoc />
    protected override async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, ModFileDto>>> GetHashesAsync(
        ResolvedProfile profile, IReadOnlyList<string> path, CancellationToken cancellationToken)
    {
        List<SyncPath> pathsToHash;
        if (path.Count > 0)
        {
            logger.LogDebug("Client requested {Count} specific paths", path.Count);
#if NARCONET_DEBUG_LOGGING
            foreach (string requested in path)
            {
                logger.LogDebug("  - {ReqPath}", requested);
            }
#endif
            pathsToHash = profile.SyncPaths.Where(syncPath => path.Contains(syncPath.Path)).ToList();
            logger.LogDebug("Hashing {Count} paths", pathsToHash.Count);
        }
        else
        {
            logger.LogDebug("Hashing all sync paths");
            pathsToHash = profile.SyncPaths.ToList();
        }

        Dictionary<string, Dictionary<string, ModFile>> hashResults =
            await syncService.HashModFilesAsync(pathsToHash, profile, cancellationToken);

        if (profile.HoldsBackFirstTimeFiles)
        {
            // Copies, because the listing is cached and shared with clients that do know the rule.
            hashResults = hashResults.ToDictionary(
                path => path.Key,
                path => path.Value.ToDictionary(
                    file => file.Key,
                    file => file.Value.Once > 0 ? file.Value with { Hash = string.Empty } : file.Value,
                    path.Value.Comparer),
                hashResults.Comparer);
        }

        foreach (KeyValuePair<string, Dictionary<string, ModFile>> pathHash in hashResults)
        {
            logger.LogDebug("Path '{Path}' has {Count} files", pathHash.Key, pathHash.Value.Count);
        }

        // Projected onto the contract's type so a change to ModFile cannot alter the wire format.
        return hashResults.ToDictionary(
            entry => entry.Key,
            entry => (IReadOnlyDictionary<string, ModFileDto>)entry.Value.ToDictionary(
                file => file.Key,
                file => new ModFileDto(
                    file.Value.Hash,
                    file.Value.Directory,
                    file.Value.Group ? true : null,
                    file.Value.Once > 0 ? file.Value.Once : null)));
    }

    /// <inheritdoc />
    protected override async Task FetchFileAsync(HttpContext context, ResolvedProfile profile, CancellationToken cancellationToken)
    {
        string requestPath = context.Request.Path.Value ?? string.Empty;
        string filePath = Uri.UnescapeDataString(
            requestPath.StartsWith(NarcoNetRoutes.FetchFile, StringComparison.Ordinal)
                ? requestPath[NarcoNetRoutes.FetchFile.Length..]
                : string.Empty);

        string clientIp = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        try
        {
            if (syncService.ResolveDownload(filePath, profile) is not { } sanitizedPath)
            {
                context.Response.StatusCode = 404;
                await context.Response.WriteAsync($"Attempt to access non-existent path {filePath}", cancellationToken);
                return;
            }

            FileInfo fileInfo = new(sanitizedPath);
            string extension = Path.GetExtension(filePath);
            string mimeType = mimeTypeHelper.GetMimeType(extension) ?? "application/octet-stream";

            logger.LogInformation("Serving file '{FilePath}' ({FileSize} bytes) to {ClientIp}",
                filePath, fileInfo.Length, clientIp);

            context.Response.ContentType = mimeType;
            context.Response.StatusCode = 200;

            bool useGzip = context.Request.Headers.AcceptEncoding.ToString()
                .Contains("gzip", StringComparison.OrdinalIgnoreCase);

            // Shared for write and delete, the terms the hashing reads on. A file its own mod holds
            // open is listed, so it must be servable too.
            await using FileStream fileStream = new(sanitizedPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 65536, true);

            if (useGzip)
            {
                context.Response.Headers.ContentEncoding = "gzip";
                context.Response.Headers[NarcoNetHeaders.XUncompressedLength] = fileInfo.Length.ToString();
                // Content-Length omitted — compressed size unknown ahead of time (chunked transfer)

                await using var gzipStream = new GZipStream(context.Response.Body, CompressionLevel.Fastest, leaveOpen: true);
                await fileStream.CopyToAsync(gzipStream, 65536, cancellationToken);
            }
            else
            {
                context.Response.Headers["Accept-Ranges"] = "bytes";
                context.Response.ContentLength = fileInfo.Length;

                await fileStream.CopyToAsync(context.Response.Body, 65536, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Client disconnected mid-transfer — not a server error
            logger.LogDebug("Client {ClientIp} disconnected while downloading '{FilePath}'", clientIp, filePath);
        }
        catch (UnauthorizedAccessException ex)
        {
            context.Response.StatusCode = 400;
            await context.Response.WriteAsync(ex.Message, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error reading file '{FilePath}'", filePath);
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = 500;
                await context.Response.WriteAsync($"NarcoNet: Error reading '{filePath}'\n{ex}", cancellationToken);
            }
        }
    }

    /// <inheritdoc />
    protected override async Task GetOpenApiDocumentAsync(HttpContext context, ResolvedProfile profile, CancellationToken cancellationToken)
    {
        byte[] payload = Encoding.UTF8.GetBytes(_openApiDocument ??= RenderOpenApiDocument());

        context.Response.ContentType = "application/json";
        context.Response.StatusCode = 200;
        await context.Response.Body.WriteAsync(payload, cancellationToken);
        await context.Response.StartAsync(cancellationToken);
        await context.Response.CompleteAsync();
    }

    /// <summary>
    ///     What is installed, grouped into mods, with the versions the game itself would read.
    ///
    ///     Built from the same listing clients sync against, so it can only ever describe what this
    ///     server actually serves. Sizes are read here rather than carried on the sync wire: the sync
    ///     contract has no use for them, and one stat per file is nothing next to hashing it.
    /// </summary>
    protected override async Task GetModsAsync(
        HttpContext context, ResolvedProfile profile, CancellationToken cancellationToken)
    {
        Dictionary<string, Dictionary<string, ModFile>> hashes =
            await syncService.HashModFilesAsync(profile.SyncPaths, profile, cancellationToken);

        List<ModFileEntry> files =
        [
            .. hashes.Values
                .SelectMany(byPath => byPath.Keys)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(path => new ModFileEntry(path, SizeOf(path))),
        ];

        // Reconciled against what is served rather than by asking the filesystem again: this listing
        // has already been there, and a file it does not mention is one no client can receive.
        var served = new HashSet<string>(files.Select(file => file.Path), StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<InstalledMod> mods = ModInventory.Build(
            files, paths.ResolveFullPath, uploadProvenance.Reader(served.Contains));

        // Alongside the mods rather than on their own endpoint: a mod is a grouping for a person to
        // read, where BepInEx resolves plugins, and one folder can hold several of them. Both are
        // read off the listing that was walked here anyway.
        IReadOnlyList<ServedPlugin> plugins = ServedPlugins.In(files, paths.ResolveFullPath);

        var payload = new JsonObject
        {
            ["Mods"] = new JsonArray([.. mods.Select(Describe)]),
            ["Plugins"] = new JsonArray([.. plugins.Select(Describe)]),
        };

        context.Response.ContentType = "application/json";
        context.Response.StatusCode = 200;
        await context.Response.WriteAsync(payload.ToJsonString(), cancellationToken);
    }

    private static JsonNode Describe(ServedPlugin plugin) =>
        new JsonObject
        {
            ["Guid"] = plugin.Guid,
            ["Version"] = plugin.Version,
            ["Path"] = plugin.Path,
        };

    private static JsonNode Describe(InstalledMod mod) =>
        new JsonObject
        {
            ["Id"] = mod.Id,
            ["Name"] = mod.Name,
            ["ClientVersion"] = mod.ClientVersion,
            ["ClientVersionPath"] = mod.Client?.Path,
            ["ServerVersion"] = mod.ServerVersion,
            ["ServerVersionPath"] = mod.Server?.Path,
            ["Kind"] = mod.Kind.ToString().ToLowerInvariant(),
            ["Attribution"] = mod.Attribution.ToString().ToLowerInvariant(),
            ["Size"] = mod.Size,
            ["Files"] = new JsonArray(
            [
                .. mod.Files.Select(file => (JsonNode)new JsonObject
                {
                    ["Path"] = file.Path,
                    ["Size"] = file.Size,
                }),
            ]),
        };

    private long SizeOf(string path)
    {
        try
        {
            return new FileInfo(paths.ResolveFullPath(path)).Length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A file that went between the walk and here. Reporting nothing beats failing the list.
            return 0;
        }
    }

    /// <summary>
    ///     Let a client check its key and read the limits before sending an archive that may be
    ///     gigabytes, and tell the two failures apart: this server does not do uploads (403), or it
    ///     does and that is not the key (401).
    ///
    ///     Advisory only. Nothing here is a promise: the key can be rotated between this call and the
    ///     upload, and free disk is a number that moves. The upload checks everything again.
    /// </summary>
    protected override async Task GetUploadCapabilitiesAsync(
        HttpContext context, ResolvedProfile profile, CancellationToken cancellationToken)
    {
        if (await RefuseUnlessAuthorisedAsync(context, cancellationToken))
        {
            return;
        }

        var capabilities = new JsonObject
        {
            ["Enabled"] = true,
            ["MaxArchiveBytes"] = _config!.Upload.MaxArchiveBytes ?? 0,
            ["FreeDiskBytes"] = FreeStagingBytes(),
            ["AllowedRoots"] = new JsonArray([.. UploadRoots.Allowed.Select(root => JsonValue.Create(root))]),
            ["ServerVersion"] = _modVersion,
        };

        context.Response.ContentType = "application/json";
        context.Response.StatusCode = 200;
        await context.Response.WriteAsync(capabilities.ToJsonString(), cancellationToken);
    }

    /// <summary>
    ///     Take an archive off the wire and stage it. Nothing is unpacked and nothing reaches the
    ///     game root here — this only gets the bytes somewhere safe to look at them.
    /// </summary>
    protected override async Task UploadArchiveAsync(
        HttpContext context, ResolvedProfile profile, string? name, CancellationToken cancellationToken)
    {
        if (await RefuseUnlessAuthorisedAsync(context, cancellationToken))
        {
            return;
        }

        UploadOutcome outcome = await uploadStaging.StageAsync(context, name, _config!.Upload, cancellationToken);

        if (outcome.Staged is not { } staged)
        {
            await WriteUploadRefusalAsync(context, outcome.Status, outcome.Message, cancellationToken);

            return;
        }

        var accepted = new JsonObject
        {
            ["Id"] = staged.Id,
            ["Name"] = staged.Name,
            ["Bytes"] = staged.Bytes,
            ["RestartRequired"] = staged.Plan.RestartRequired,
            ["GameRunning"] = GameHoldsWhatThisWrites(staged.Plan.Roots),
            ["Roots"] = new JsonArray([.. staged.Plan.Roots.Select(root => JsonValue.Create(root))]),
            ["UnservedRoots"] = new JsonArray(
                [.. UnservedRoots(staged.Plan.Roots).Select(root => JsonValue.Create(root))]),
            ["Incompatible"] = new JsonArray(
            [
                .. staged.Plan.Incompatible.Select(entry => (JsonNode)new JsonObject
                {
                    ["Path"] = entry.Path,
                    ["Reason"] = entry.Reason,
                }),
            ]),
            ["Files"] = new JsonArray(
            [
                .. staged.Plan.Files.Select(file => (JsonNode)new JsonObject
                {
                    ["Path"] = file.Path,
                    ["Size"] = file.Size,
                    ["Replaces"] = file.Replaces,
                }),
            ]),
        };

        context.Response.ContentType = "application/json";
        context.Response.StatusCode = outcome.Status;
        await context.Response.WriteAsync(accepted.ToJsonString(), cancellationToken);
    }

    /// <summary>
    ///     Install a staged archive. The step the admin agrees to after reading the plan, and the
    ///     first point at which anything outside NarcoNet's data folder changes.
    /// </summary>
    protected override async Task ApplyUploadAsync(
        HttpContext context, ResolvedProfile profile, string? id, CancellationToken cancellationToken)
    {
        if (await RefuseUnlessAuthorisedAsync(context, cancellationToken))
        {
            return;
        }

        UploadOutcome reopened = uploadStaging.Reopen(id);
        if (reopened.Staged is not { } staged)
        {
            await WriteUploadRefusalAsync(context, reopened.Status, reopened.Message, cancellationToken);

            return;
        }

        ApplyResult result = uploadApply.Apply(staged.Path, staged.Plan.Files);

        // Only the files nothing else could attribute, and only what actually landed — a half-applied
        // archive must not claim what it never wrote.
        uploadProvenance.RecordUpload(
            [.. result.Files.Select(file => file.Path)], staged.Name, paths.ResolveFullPath);

        // Whatever happened, the archive has served its purpose — a half-applied one is not something
        // to retry blindly, and the admin has the report to act on.
        uploadStaging.DiscardStaged(staged.Id);

        // The hashes clients compare against are now stale, and the watcher may not see a burst of
        // writes it was not watching for.
        syncService.InvalidateHashCache();

        var report = new JsonObject
        {
            ["Id"] = staged.Id,
            ["RestartRequired"] = result.RestartRequired,
            ["GameRunning"] = GameHoldsWhatThisWrites(staged.Plan.Roots),
            ["UnservedRoots"] = new JsonArray(
                [.. UnservedRoots(staged.Plan.Roots).Select(root => JsonValue.Create(root))]),
            ["Incompatible"] = new JsonArray(
            [
                .. staged.Plan.Incompatible.Select(entry => (JsonNode)new JsonObject
                {
                    ["Path"] = entry.Path,
                    ["Reason"] = entry.Reason,
                }),
            ]),
            ["RenamedAside"] = new JsonArray(
                [.. result.Files.Where(f => f.RenamedAside).Select(f => JsonValue.Create(f.Path))]),
            ["Files"] = new JsonArray(
            [
                .. result.Files.Select(file => (JsonNode)new JsonObject
                {
                    ["Path"] = file.Path,
                    ["Replaced"] = file.Replaced,
                }),
            ]),
        };

        if (result.Failure != null)
        {
            report["Failure"] = result.Failure;
        }

        context.Response.ContentType = "application/json";
        context.Response.StatusCode = result.Failure == null ? 200 : 500;
        await context.Response.WriteAsync(report.ToJsonString(), cancellationToken);
    }

    /// <summary>For an admin who reads the plan and says no.</summary>
    protected override async Task DiscardUploadAsync(
        HttpContext context, ResolvedProfile profile, string? id, CancellationToken cancellationToken)
    {
        if (await RefuseUnlessAuthorisedAsync(context, cancellationToken))
        {
            return;
        }

        uploadStaging.DiscardStaged(id);

        context.Response.StatusCode = 204;
    }

    /// <summary>
    ///     The two refusals every upload endpoint shares. True when one was written and the caller
    ///     should stop.
    /// </summary>
    private async Task<bool> RefuseUnlessAuthorisedAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (!uploadKeys.Enabled)
        {
            await WriteUploadRefusalAsync(context, 403,
                "NarcoNet: this server does not accept uploads. An admin enables them with 'upload.enabled' "
                + "in config.yaml.", cancellationToken);

            return true;
        }

        if (!uploadKeys.Matches(context.Request.Headers[NarcoNetHeaders.UploadKey].FirstOrDefault()))
        {
            await WriteUploadRefusalAsync(context, 401,
                $"NarcoNet: that is not this server's upload key. It is in "
                + $"{NarcoNetConstants.ServerDataDirectoryName}/{UploadKeyService.FileName} on the server.",
                cancellationToken);

            return true;
        }

        return false;
    }

    /// <summary>
    ///     Whether the game is running on this machine and holds files this archive writes.
    ///
    ///     Both halves matter. A server mod is nothing to the game, so an admin mid-session gets no
    ///     warning about one; a client mod is, and the running game keeps the old copy until they
    ///     quit — which reads as the upload having done nothing.
    ///
    ///     Worth saying on Linux especially, where the writes all succeed and there is no lock error
    ///     to hint at it.
    /// </summary>
    private bool GameHoldsWhatThisWrites(IReadOnlyList<string> roots) =>
        roots.Any(root => !root.StartsWith(
            ConfigService.ServerDirName + "/", StringComparison.OrdinalIgnoreCase))
        && GameIsRunning();

    /// <summary>Looking for the game, so a test can be run with and without one.</summary>
    internal Func<bool> GameIsRunning { get; set; } = GameProcess.IsRunning;

    /// <summary>
    ///     Roots the archive writes into that no enabled sync path covers.
    ///
    ///     Uploading is not the same as serving: files can land correctly and reach nobody, which
    ///     looks exactly like a failed upload from the client's side. Reported so the admin is told
    ///     rather than left wondering; NarcoNet does not edit config.yaml to fix it.
    /// </summary>
    private List<string> UnservedRoots(IReadOnlyList<string> roots) =>
    [
        .. roots.Where(root => !_config!.SyncPaths.Any(sync =>
            sync.Enabled
            && (root.Equals(sync.Path, StringComparison.OrdinalIgnoreCase)
                || root.StartsWith(sync.Path + "/", StringComparison.OrdinalIgnoreCase)
                || sync.Path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase)))),
    ];

    private static async Task WriteUploadRefusalAsync(
        HttpContext context, int status, string message, CancellationToken cancellationToken)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "text/plain";
        await context.Response.WriteAsync(message, cancellationToken);
    }

    /// <summary>
    ///     Free space where an upload would be staged. Zero when it cannot be read, which reads as
    ///     "do not promise anything" rather than as an error — this endpoint is advisory.
    /// </summary>
    private long FreeStagingBytes()
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(paths.ModFolder) ?? paths.ModFolder).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 0;
        }
    }

    /// <summary>
    ///     The embedded contract with its version placeholder replaced by the running version, so a
    ///     client reading the document off a live server learns what that server is.
    /// </summary>
    private string RenderOpenApiDocument()
    {
        using Stream stream = typeof(NarcoNetHttpListener).Assembly.GetManifestResourceStream(OpenApiResourceName)
                              ?? throw new InvalidOperationException(
                                  $"NarcoNet: '{OpenApiResourceName}' is missing from the assembly. " +
                                  "Run 'mise run api:generate' and rebuild.");

        JsonNode document = JsonNode.Parse(stream)
                            ?? throw new InvalidOperationException("NarcoNet: the embedded OpenAPI document is empty.");

        if (document["info"] is JsonObject info)
        {
            info["version"] = _modVersion ?? string.Empty;
        }

        return document.ToJsonString();
    }
}
