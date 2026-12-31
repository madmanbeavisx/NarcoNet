using JetBrains.Annotations;

using Microsoft.Extensions.Logging;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Server.Utilities;
using NarcoNet.Utilities;

using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Spt.Mod;

using Range = SemanticVersioning.Range;
using Version = SemanticVersioning.Version;

#pragma warning disable IDE0160
namespace NarcoNet.Server;
#pragma warning restore IDE0160

/// <summary>
///     Metadata for the NarcoNet server mod
/// </summary>
[UsedImplicitly]
public record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = NarcoNetConstants.PluginGuid;
    public string Name { get; init; } = NarcoNetConstants.ProductName;
    public string Author { get; init; } = NarcoNetConstants.Author;
    public List<string>? Contributors { get; init; }
    public Version Version { get; init; } = new(NarcoNetVersion.Version);
    public Range SptVersion { get; init; } = new("~5.0.0");
    public bool HasPrepatcher { get; init; }
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, Range>? ModDependencies { get; init; }
    public string? Url { get; init; }
    public string License { get; init; } = "MIT";
}

/// <summary>
///     Main NarcoNet server mod class
/// </summary>
[Injectable(TypePriority = OnLoadOrder.Preload + 2), UsedImplicitly]
public class NarcoNetServer(
    ILogger<NarcoNetServer> logger,
    ConfigService configService,
    NarcoNetHttpListener httpListener,
    FileWatcherService fileWatcherService,
    SyncService syncService,
    ServerPathService serverPaths,
    UploadKeyService uploadKeys,
    UploadStagingService uploadStaging,
    UploadApplyService uploadApply,
    UploadProvenanceService uploadProvenance)
    : IOnLoad
{
    private static bool _loadFailed;

    public async Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
#if NARCONET_DEBUG_LOGGING
            logger.LogDebug("OnLoadAsync starting...");
#endif
            string modPath = serverPaths.ModFolder;

#if NARCONET_DEBUG_LOGGING
            logger.LogDebug("Mod path found: {ModPath}", modPath);
#endif

            // Load configuration
            NarcoNetConfig config = await configService.LoadConfigAsync(modPath);
#if NARCONET_DEBUG_LOGGING
            logger.LogDebug("Configuration loaded successfully");
            logger.LogDebug("Sync paths configured: {SyncPathsCount}", config.SyncPaths.Count);
            foreach (var syncPath in config.SyncPaths)
            {
                logger.LogDebug("  - {SyncPathPath} (Enabled: {SyncPathEnabled}, RestartRequired: {SyncPathRestartRequired}, Enforced: {SyncPathEnforced})", syncPath.Path, syncPath.Enabled, syncPath.RestartRequired, syncPath.Enforced);
            }
#endif

            // Diagnostics go in the mod's own folder: the server's working directory belongs to the
            // installed image in a container and is not writable by the user the server runs as.
            syncService.DiagnosticsDirectory =
                Path.Combine(modPath, NarcoNetConstants.ServerDataDirectoryName);

            syncService.StrictPaths = config.StrictPaths;

            // After the config is read, because whether there is a key at all is a config decision.
            uploadKeys.Initialize(modPath, config.Upload);

            // Inside the data folder, which is the one place never served — an archive staged under a
            // sync path would be handed to clients while it was still arriving.
            uploadStaging.StagingRoot = Path.Combine(
                modPath,
                NarcoNetConstants.ServerDataDirectoryName,
                UploadStagingService.StagingDirectoryName);

            // So an archive cannot overwrite NarcoNet itself, and so the plan can say which files
            // it replaces rather than only which it writes.
            uploadStaging.ModFolderRelative =
                PathHelper.ToUnixPath(Path.GetRelativePath(serverPaths.GameRoot, modPath)).TrimEnd('/');
            uploadStaging.Exists = relative => File.Exists(serverPaths.ResolveFullPath(relative));

            // Nothing can be in flight while the server is starting, so anything here is debris.
            uploadStaging.SweepAbandoned();

            // Startup is the one moment nothing holds these open.
            uploadApply.SweepRenamedAside(config.SyncPaths.Select(syncPath => syncPath.Path));

            uploadProvenance.RecordPath = Path.Combine(
                modPath, NarcoNetConstants.ServerDataDirectoryName, UploadProvenanceService.FileName);

            LogConfiguredProfiles(config);

            foreach (string problem in GroupEntryCheck.Problems(config, serverPaths))
            {
                logger.LogWarning("NarcoNet: {Problem}", problem);
            }

            // Start watching for runtime file changes (invalidates hash cache on disk changes)
            fileWatcherService.StartWatching(config.SyncPaths);

            // Initialize HTTP listener (only if load succeeded)
            if (!_loadFailed)
            {
                httpListener.Initialize(config, NarcoNetVersion.Version);
                logger.LogInformation("NarcoNet server mod loaded successfully");
#if NARCONET_DEBUG_LOGGING
                logger.LogDebug("HTTP listener initialized successfully");
#endif
            }
        }
        catch (Exception ex)
        {
            _loadFailed = true;
            logger.LogError(ex, "Failed to load NarcoNet server mod");
            throw;
        }
    }

    /// <summary>
    ///     Report every configured profile and what it resolves to, once, at startup. An admin
    ///     setting NARCONET_PROFILE on a container needs to be able to confirm from the server log
    ///     that the name they typed exists and produces the file set they expect — before a client
    ///     ever connects.
    /// </summary>
    private void LogConfiguredProfiles(NarcoNetConfig config)
    {
        if (config.Profiles.Count == 0)
        {
            return;
        }

        logger.LogInformation("NarcoNet: {Count} sync profile(s) configured. Clients select one with the {Variable} environment variable, except groups, which the server assigns.",
            config.Profiles.Count, "NARCONET_PROFILE");

        foreach (string name in config.Profiles.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            ProfileOverride profile = config.Profiles[name];
            ResolvedProfile resolved = ProfileResolver.Resolve(
                name, new PlayerIdentity(profile.IsGroup ? name : null, true), config);

            logger.LogInformation(
                "NarcoNet:   profile '{Profile}' — {PathCount} sync path(s), {ExclusionCount} exclusion(s){Group}.",
                name, resolved.SyncPaths.Count, resolved.Exclusions.Count, DescribeGroup(profile));

            foreach (string unmatched in resolved.UnmatchedRemovals)
            {
                logger.LogWarning("NarcoNet:   profile '{Profile}' asks to remove something that is not there — {Entry}. Check for a typo; the removal does nothing.",
                    name, unmatched);
            }
        }
    }

    /// <summary>Who is in the group, so an admin can check it before anybody connects.</summary>
    private static string DescribeGroup(ProfileOverride profile)
    {
        if (!profile.IsGroup)
        {
            return string.Empty;
        }

        string admins = profile.FikaAdmins ? "Fika's admins and " : string.Empty;

        return $"; a group for {admins}{profile.Members.Count} listed player(s), with {profile.Only.Count} entries only for them";
    }
}
