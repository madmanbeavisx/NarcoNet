using System.Collections;
using System.Text;
using System.Text.RegularExpressions;

using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using Comfort.Common;
using EFT.UI;
using NarcoNet.Services;
using NarcoNet.UI;
using NarcoNet.Utilities;
using SPT.Common.Utils;
using UnityEngine;

namespace NarcoNet;
using SyncPathFileList = Dictionary<string, List<string>>;
using SyncPathModFiles = Dictionary<string, Dictionary<string, ModFile>>;

/// <summary>
///     Main NarcoNet client plugin that coordinates file synchronization between SPT server and client
/// </summary>
[BepInPlugin("com.madmanbeavis.narconet.client", "MadManBeavis's NarcoNet", NarcoNetVersion.Version)]
public class NarcoPlugin : BaseUnityPlugin, IDisposable
{
    // Static paths
    private static readonly string NarcoNetDir = Path.Combine(Directory.GetCurrentDirectory(), "NarcoNet_Data");
    private static readonly string PendingUpdatesDir = Path.Combine(NarcoNetDir, "PendingUpdates");
    private static readonly string PreviousSyncPath = Path.Combine(NarcoNetDir, "PreviousSync.json");
    private static readonly string LocalHashesPath = Path.Combine(NarcoNetDir, "LocalHashes.json");
    private static readonly string RemovedFilesPath = Path.Combine(NarcoNetDir, "RemovedFiles.json");
    private static readonly string LocalExclusionsPath = Path.Combine(NarcoNetDir, "Exclusions.json");
    public new static readonly ManualLogSource Logger = BepInEx.Logging.Logger.CreateLogSource("NarcoNet");

    // Services
    private readonly IClientUIService _uiService;
    private readonly IClientConfigService _configService;
    private readonly IClientSyncService _syncService;
    private readonly IClientInitializationService _initService;
    private readonly ServerModule _server;

    // State
    private SyncPathFileList _addedFiles = [];
    private SyncPathFileList _updatedFiles = [];
    private SyncPathFileList _removedFiles = [];
    private SyncPathFileList _createdDirectories = [];
    private SyncPathModFiles _previousSync = [];
    private SyncPathModFiles _localModFiles = [];
    private SyncPathModFiles _remoteModFiles = [];
    private List<string> _localExclusions = [];
    private List<string>? _optional;
    private List<string>? _required;
    private List<string>? _noRestart;
    private bool _pluginFinished;
    private CancellationTokenSource _cts = new();

    /// <summary>
    ///     Constructor - initializes services
    /// </summary>
    public NarcoPlugin()
    {
        _server = new ServerModule(Info.Metadata.Version);
        _uiService = new ClientUIService();
        _configService = new ClientConfigService();
        _syncService = new ClientSyncService(Logger, _server);
        _initService = new ClientInitializationService();
    }

    private int UpdateCount =>
        _syncService.GetUpdateCount(
            _addedFiles,
            _updatedFiles,
            _removedFiles,
            _createdDirectories,
            _configService.EnabledSyncPaths,
            _configService.DeleteRemovedFiles.Value
        );

    private List<SyncPath> EnabledSyncPaths => _configService.EnabledSyncPaths;

    private bool SilentMode =>
        _syncService.IsSilentMode(
            _addedFiles,
            _updatedFiles,
            _removedFiles,
            _createdDirectories,
            _configService.EnabledSyncPaths,
            _configService.DeleteRemovedFiles.Value,
            _configService.IsHeadless()
        );

    private bool NoRestartMode =>
        !_syncService.IsRestartRequired(
            _addedFiles,
            _updatedFiles,
            _removedFiles,
            _createdDirectories,
            _configService.EnabledSyncPaths,
            _configService.DeleteRemovedFiles.Value
        );

    private List<string> Optional =>
        _optional ??= EnabledSyncPaths
            .Where(syncPath => !syncPath.Enforced)
            .SelectMany(syncPath =>
                _addedFiles[syncPath.Path]
                    .Select(file => $"ADDED {file}")
                    .Concat(_updatedFiles[syncPath.Path].Select(file => $"UPDATED {file}"))
                    .Concat(_configService.DeleteRemovedFiles.Value || syncPath.Enforced
                        ? _removedFiles[syncPath.Path].Select(file => $"REMOVED {file}")
                        : [])
                    .Concat(_createdDirectories[syncPath.Path].Select(file => $@"CREATED {file}\"))
            )
            .ToList();

    private List<string> Required =>
        _required ??= EnabledSyncPaths
            .Where(syncPath => syncPath.Enforced)
            .SelectMany(syncPath =>
                _addedFiles[syncPath.Path]
                    .Select(file => $"ADDED {file} [enforced]")
                    .Concat(_updatedFiles[syncPath.Path].Select(file => $"UPDATED {file} [enforced]"))
                    .Concat(_configService.DeleteRemovedFiles.Value
                        ? _removedFiles[syncPath.Path].Select(file => $"REMOVED {file} [enforced]")
                        : [])
                    .Concat(_createdDirectories[syncPath.Path].Select(file => $@"CREATED {file}\ [enforced]"))
            )
            .ToList();

    private List<string> NoRestart =>
        _noRestart ??= EnabledSyncPaths
            .Where(syncPath => !syncPath.RestartRequired)
            .SelectMany(syncPath =>
                _addedFiles[syncPath.Path]
                    .Concat(_updatedFiles[syncPath.Path])
                    .Concat(_configService.DeleteRemovedFiles.Value || syncPath.Enforced
                        ? _removedFiles[syncPath.Path]
                        : [])
                    .Concat(_createdDirectories[syncPath.Path])
            )
            .ToList();

    /// <summary>
    ///     Whether there are non-enforced removed files that the user could choose to keep.
    /// </summary>
    private bool HasRemovableFiles =>
        _configService.DeleteRemovedFiles.Value &&
        EnabledSyncPaths.Any(sp =>
            !sp.Enforced &&
            _removedFiles.TryGetValue(sp.Path, out var files) &&
            files.Count > 0);

    /// <summary>
    ///     Returns a removed files list containing only enforced-path removals.
    ///     Used when the user checks "Keep deleted files" — non-enforced removals are skipped
    ///     while enforced removals are still applied.
    /// </summary>
    private SyncPathFileList FilterEnforcedRemovals() =>
        EnabledSyncPaths.ToDictionary(
            sp => sp.Path,
            sp => sp.Enforced ? _removedFiles[sp.Path] : new List<string>(),
            StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     Unity lifecycle - registers console command
    /// </summary>
    private void Awake()
    {
        ConsoleScreen.Processor.RegisterCommand(
            "narconet",
            () =>
            {
                ConsoleScreen.Log("Checking for updates.");
                StartCoroutine(StartPlugin());
            }
        );
    }

    /// <summary>
    ///     Unity lifecycle - starts the plugin initialization
    /// </summary>
    public void Start()
    {
        StartCoroutine(StartPlugin());
    }

    /// <summary>
    ///     Unity lifecycle - handles UI visibility management
    /// </summary>
    public void Update()
    {
        _uiService.HandleGameUIVisibility(_uiService.IsAnyWindowActive);

        if (!_uiService.IsAnyWindowActive && _pluginFinished)
        {
            _pluginFinished = false;
            _uiService.HandleGameUIVisibility(false);
        }
    }

    /// <summary>
    ///     Unity lifecycle - delegates UI rendering to service
    /// </summary>
    private void OnGUI()
    {
        _uiService.DrawWindows();
    }

    /// <summary>
    ///     Disposes resources
    /// </summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    ///     Analyzes differences between local and remote files, then shows update UI or silently syncs
    /// </summary>
    private void AnalyzeModFiles(SyncPathModFiles localModFiles)
    {
        _syncService.AnalyzeModFiles(
            localModFiles,
            _remoteModFiles,
            _previousSync,
            EnabledSyncPaths,
            out _addedFiles,
            out _updatedFiles,
            out _removedFiles,
            out _createdDirectories
        );

        if (UpdateCount > 0)
        {
            if (SilentMode)
            {
                Task.Run(() => SyncMods(_addedFiles, _updatedFiles, _createdDirectories));
            }
            else
            {
                _uiService.ShowUpdateWindow(
                    Optional,
                    Required,
                    (keepDeletedFiles) => Task.Run(() => SyncMods(
                        _addedFiles, _updatedFiles, _createdDirectories,
                        keepDeletedFiles ? FilterEnforcedRemovals() : null!)),
                    Required.Count != 0 && Optional.Count == 0 ? null : SkipUpdatingMods,
                    HasRemovableFiles
                );
            }
        }
        else
        {
            _syncService.WriteNarcoNetData(_remoteModFiles, _removedFiles, EnabledSyncPaths, _configService.DeleteRemovedFiles.Value);
        }
    }

    /// <summary>
    ///     Handles user skipping optional updates - only syncs enforced changes
    /// </summary>
    private void SkipUpdatingMods()
    {
        SyncPathFileList enforcedAddedFiles = EnabledSyncPaths.ToDictionary(
            syncPath => syncPath.Path,
            syncPath => syncPath.Enforced ? _addedFiles[syncPath.Path] : [],
            StringComparer.OrdinalIgnoreCase
        );

        SyncPathFileList enforcedUpdatedFiles = EnabledSyncPaths.ToDictionary(
            syncPath => syncPath.Path,
            syncPath => syncPath.Enforced ? _updatedFiles[syncPath.Path] : [],
            StringComparer.OrdinalIgnoreCase
        );

        SyncPathFileList enforcedCreatedDirectories = EnabledSyncPaths.ToDictionary(
            syncPath => syncPath.Path,
            syncPath => syncPath.Enforced ? _createdDirectories[syncPath.Path] : [],
            StringComparer.OrdinalIgnoreCase
        );

        if (
            enforcedAddedFiles.Values.Any(files => files.Any())
            || enforcedUpdatedFiles.Values.Any(files => files.Any())
            || enforcedCreatedDirectories.Values.Any(files => files.Any())
        )
        {
            Task.Run(() => SyncMods(enforcedAddedFiles, enforcedUpdatedFiles, enforcedCreatedDirectories));
        }
        else
        {
            // Update PreviousSync.json even when skipping, so the client's view of
            // remote state stays current. Without this, excluded/removed files would
            // trigger the update dialog on every restart.
            _syncService.WriteNarcoNetData(_remoteModFiles, _removedFiles, EnabledSyncPaths, _configService.DeleteRemovedFiles.Value);
            _pluginFinished = true;
            _uiService.HideAllWindows();
        }
    }

    /// <summary>
    ///     Downloads and synchronizes mod files, showing progress UI
    /// </summary>
    private async Task SyncMods(SyncPathFileList filesToAdd, SyncPathFileList filesToUpdate,
        SyncPathFileList directoriesToCreate, SyncPathFileList filesToRemove = null!)
    {
        _uiService.HideAllWindows();

        var effectiveRemovedFiles = filesToRemove ?? _removedFiles;

        if (!_configService.IsHeadless())
        {
            _uiService.ShowProgressWindow();
        }

        Progress<(int current, int total)> progress = new(p =>
        {
            _uiService.UpdateProgress(p.current, p.total,
                Required.Count != 0 || NoRestart.Count != 0 ? null : () => Task.Run(CancelUpdatingMods));
        });

        Progress<(long current, long total)> byteProgress = new(p =>
        {
            _uiService.UpdateByteProgress(p.current, p.total);
        });

        try
        {
            await _syncService.SyncModsAsync(
                filesToAdd,
                filesToUpdate,
                directoriesToCreate,
                effectiveRemovedFiles,
                EnabledSyncPaths,
                _configService.DeleteRemovedFiles.Value,
                PendingUpdatesDir,
                progress,
                byteProgress,
                _cts.Token
            );

            _uiService.HideProgressWindow();

            if (!_cts.IsCancellationRequested)
            {
                if (NoRestartMode)
                {
                    // No restart-required files changed — updates were applied immediately.
                    _syncService.WriteNarcoNetData(_remoteModFiles, _removedFiles, EnabledSyncPaths, _configService.DeleteRemovedFiles.Value);
                    if (Directory.Exists(PendingUpdatesDir))
                    {
                        Directory.Delete(PendingUpdatesDir, true);
                    }
                    _pluginFinished = true;
                }
                else
                {
                    if (!_configService.IsHeadless())
                        _uiService.ShowRestartWindow(() => ApplyPendingUpdatesInProcess(effectiveRemovedFiles));
                    else
                        ApplyPendingUpdatesInProcess(effectiveRemovedFiles);
                }
            }
        }
        catch (Exception)
        {
            _uiService.HideProgressWindow();
            if (!_configService.IsHeadless())
            {
                _uiService.ShowErrorWindow(Application.Quit);
            }
            throw;
        }
    }

    /// <summary>
    ///     Cancels the download process and cleans up pending updates
    /// </summary>
    private async Task CancelUpdatingMods()
    {
        _uiService.HideProgressWindow();
        _cts.Cancel();

        if (Directory.Exists(PendingUpdatesDir))
        {
            Directory.Delete(PendingUpdatesDir, true);
        }

        _pluginFinished = true;
        await Task.CompletedTask;
    }

    /// <summary>
    ///     Applies pending restart-required updates in-process, then exits.
    ///     Copies staged files from PendingUpdates/, creates directories, and
    ///     deletes removed files — all using rename-then-copy/rename fallback
    ///     for locked DLLs.
    /// </summary>
    private void ApplyPendingUpdatesInProcess(SyncPathFileList effectiveRemovedFiles)
    {
        Logger.LogInfo("Applying restart-required updates in-process...");

        string gameRoot = Directory.GetCurrentDirectory();

        try
        {
            // Copy files from PendingUpdates/ to game root
            if (Directory.Exists(PendingUpdatesDir))
            {
                foreach (string src in Directory.EnumerateFiles(PendingUpdatesDir, "*", SearchOption.AllDirectories))
                {
                    string relativePath = src.Substring(PendingUpdatesDir.Length)
                        .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    string dst = Path.Combine(gameRoot, relativePath);
                    string? dstDir = Path.GetDirectoryName(dst);
                    if (!string.IsNullOrEmpty(dstDir) && !Directory.Exists(dstDir))
                        Directory.CreateDirectory(dstDir);
                    try
                    {
                        File.Copy(src, dst, true);
                    }
                    catch (IOException)
                    {
                        string backup = dst + ".narconet_old";
                        if (File.Exists(backup)) File.Delete(backup);
                        File.Move(dst, backup);
                        File.Copy(src, dst);
                        Logger.LogDebug($"Replaced locked file via rename: {relativePath}");
                    }
                    Logger.LogDebug($"Copied: {relativePath}");
                }
            }

            // Create directories (restart-required paths only)
            foreach (SyncPath syncPath in EnabledSyncPaths.Where(sp => sp.RestartRequired))
            {
                foreach (string dir in _createdDirectories[syncPath.Path])
                {
                    try
                    {
                        string fullPath = Path.Combine(gameRoot, Sync.StripParentPrefix(dir));
                        Directory.CreateDirectory(fullPath);
                        Logger.LogDebug($"Created directory: {dir}");
                    }
                    catch (Exception ex)
                    {
                        Logger.LogError($"Failed to create directory '{dir}': {ex.Message}");
                    }
                }
            }

            // Delete files (restart-required paths, respecting DeleteRemovedFiles/Enforced)
            foreach (SyncPath syncPath in EnabledSyncPaths.Where(sp => sp.RestartRequired))
            {
                if (!(_configService.DeleteRemovedFiles.Value || syncPath.Enforced))
                    continue;

                if (!effectiveRemovedFiles.TryGetValue(syncPath.Path, out var removeFiles))
                    continue;

                foreach (string file in removeFiles)
                {
                    try
                    {
                        string fullPath = Path.Combine(gameRoot, Sync.StripParentPrefix(file));
                        if (File.Exists(fullPath))
                        {
                            try
                            {
                                File.Delete(fullPath);
                            }
                            catch (IOException)
                            {
                                string backup = fullPath + ".narconet_old";
                                if (File.Exists(backup)) File.Delete(backup);
                                File.Move(fullPath, backup);
                                Logger.LogDebug($"Renamed locked file for deletion: {file}");
                            }
                            Logger.LogDebug($"Deleted: {file}");
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.LogError($"Failed to delete file '{file}': {ex.Message}");
                    }
                }
            }

            // Persist sync data
            _syncService.WriteNarcoNetData(_remoteModFiles, _removedFiles, EnabledSyncPaths, _configService.DeleteRemovedFiles.Value);

            // Clean up
            if (Directory.Exists(PendingUpdatesDir))
                Directory.Delete(PendingUpdatesDir, true);
            if (File.Exists(RemovedFilesPath))
                File.Delete(RemovedFilesPath);

            Logger.LogInfo("Restart-required updates applied successfully. Exiting for restart.");
        }
        catch (Exception ex)
        {
            Logger.LogError($"Failed to apply pending updates in-process: {ex.Message}");
            Logger.LogError($"Stack trace: {ex.StackTrace}");
        }

        Application.Quit();
    }

    /// <summary>
    ///     Removes .narconet_old files left behind by the rename-then-copy update strategy.
    ///     These are DLLs that were memory-mapped when we updated them — we renamed them
    ///     out of the way and copied the new version. Now that the process restarted,
    ///     the old files are no longer mapped and can be deleted.
    /// </summary>
    private static void CleanupRenamedFiles()
    {
        try
        {
            string gameRoot = Directory.GetCurrentDirectory();
            foreach (string file in Directory.EnumerateFiles(gameRoot, "*.narconet_old", SearchOption.AllDirectories))
            {
                try
                {
                    File.Delete(file);
                    Logger.LogDebug($"Cleaned up old file: {file}");
                }
                catch (Exception ex)
                {
                    Logger.LogWarning($"Could not delete {file}: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning($"Error during old file cleanup: {ex.Message}");
        }
    }

    /// <summary>
    ///     Main plugin initialization coroutine - fetches server config and checks for updates
    /// </summary>
    private IEnumerator StartPlugin()
    {
        _cts = new CancellationTokenSource();

        // Clean up .narconet_old files left over from rename-then-copy updates
        CleanupRenamedFiles();

        if (Directory.Exists(PendingUpdatesDir) || File.Exists(RemovedFilesPath))
        {
            Logger.LogWarning(
                "Found pending updates from previous session. Check 'NarcoNet_Data/Updater.log' for details."
            );
        }

        Logger.LogDebug("Requesting server version...");
        Task<string> versionTask = _server.GetNarcoNetVersion();
        yield return new WaitUntil(() => versionTask is { IsCompleted: true });
        try
        {
            string? version = versionTask.Result;

            Logger.LogInfo($"NarcoNet plugin loaded");
            Logger.LogDebug($"Server version: {version}");
            if (version != Info.Metadata.Version.ToString())
            {
                Logger.LogWarning(
                    $"Version mismatch: Server is running {version}, client is running {Info.Metadata.Version}");
            }
        }
        catch (Exception e)
        {
            Logger.LogError(e);
            Chainloader.DependencyErrors.Add(
                $"Could not load {Info.Metadata.Name} due to error requesting server version. Please ensure the server mod is properly installed and try again."
            );
            yield break;
        }

        Logger.LogDebug("Requesting sync paths...");
        Task<List<SyncPath>> syncPathTask = _server.GetLocalSyncPaths();
        yield return new WaitUntil(() => syncPathTask is { IsCompleted: true });
        List<SyncPath>? syncPaths;
        try
        {
            syncPaths = syncPathTask.Result;
        }
        catch (Exception e)
        {
            Logger.LogError($"Failed to get sync paths: {e.GetType().Name}: {e.Message}");
            Logger.LogError($"Stack trace: {e.StackTrace}");
            if (e.InnerException != null)
            {
                Logger.LogError($"Inner exception: {e.InnerException.GetType().Name}: {e.InnerException.Message}");
            }
            Chainloader.DependencyErrors.Add(
                $"Could not load {Info.Metadata.Name} due to error requesting sync paths: {e.Message}"
            );
            yield break;
        }

        Logger.LogDebug("Validating sync paths...");
        string? validationError = _initService.ValidateSyncPaths(syncPaths, Directory.GetCurrentDirectory());
        if (validationError != null)
        {
            Chainloader.DependencyErrors.Add(
                $"Could not load {Info.Metadata.Name} due to invalid sync path. {validationError}"
            );
            yield break;
        }

        Logger.LogDebug("Checking for data migration...");
        new Migrator(Directory.GetCurrentDirectory()).TryMigrate(Info.Metadata.Version, syncPaths);

        Logger.LogDebug("Loading configuration...");
        try
        {
            _configService.Initialize(Config, syncPaths);
        }
        catch (Exception e)
        {
            Logger.LogError($"Failed to bind sync path configuration:\n{e}");
            Chainloader.DependencyErrors.Add(
                $"Could not load {Info.Metadata.Name} due to error binding sync path configs. Please check your server configuration and try again."
            );
        }

        Logger.LogDebug("Loading previous sync data...");
        try
        {
            _previousSync = _initService.LoadPreviousSync(PreviousSyncPath);
        }
        catch (Exception e)
        {
            Logger.LogError(e);
            Chainloader.DependencyErrors.Add(
                $"Could not load {Info.Metadata.Name} due to malformed previous sync data. Please check NarcoNet_Data/PreviousSync.json for errors or delete it, and try again."
            );
            yield break;
        }

        Logger.LogDebug("Loading local exclusions...");
        try
        {
            _localExclusions = _initService.LoadLocalExclusions(
                LocalExclusionsPath,
                _configService.IsHeadless(),
                _configService.GetHeadlessDefaultExclusions()
            );
        }
        catch (Exception e)
        {
            Logger.LogError(e);
            Chainloader.DependencyErrors.Add(
                $"Could not load {Info.Metadata.Name} due to error with local exclusions. Please check BepInEx/LogOutput.log for more information."
            );
            yield break;
        }

        Logger.LogDebug("Requesting exclusions from server...");

        List<string>? exclusions;
        Task<List<string>> exclusionsTask = _server.GetListExclusions();
        yield return new WaitUntil(() => exclusionsTask is { IsCompleted: true });
        try
        {
            exclusions = exclusionsTask.Result;
        }
        catch (Exception e)
        {
            Logger.LogError(e);
            Chainloader.DependencyErrors.Add(
                $"Could not load {Info.Metadata.Name} due to error requesting exclusions. Please ensure the server mod is properly installed and try again."
            );
            yield break;
        }

        Logger.LogDebug("Waiting for UI to initialize...");
        yield return new WaitUntil(() => Singleton<CommonUI>.Instantiated);

        Logger.LogDebug("Hashing local files...");
        if (exclusions == null)
        {
            yield break;
        }

        if (!_configService.IsHeadless())
        {
            _uiService.ShowDiagnosticWindow();
        }
        _uiService.UpdateDiagnosticStep("local_hash", "Hashing local files...", DiagnosticState.InProgress);

        {
            List<Regex> remoteExclusionRegex = exclusions.Select(Glob.CreateNoEnd).ToList();
            List<Regex> localExclusionRegex = _localExclusions.Select(Glob.CreateNoEnd).ToList();

            Task<SyncPathModFiles> localModFilesTask = Sync.HashLocalFiles(
                Directory.GetCurrentDirectory(),
                EnabledSyncPaths,
                remoteExclusionRegex,
                localExclusionRegex
            );

            yield return new WaitUntil(() => localModFilesTask.IsCompleted);

            if (localModFilesTask.IsFaulted)
            {
                Logger.LogError($"Failed to hash local files: {localModFilesTask.Exception?.GetType().Name}: {localModFilesTask.Exception?.Message}");
                if (localModFilesTask.Exception?.InnerException != null)
                {
                    Logger.LogError($"Inner exception: {localModFilesTask.Exception.InnerException.GetType().Name}: {localModFilesTask.Exception.InnerException.Message}");
                }
                Logger.LogError($"Stack trace: {localModFilesTask.Exception?.StackTrace}");
                _uiService.UpdateDiagnosticStep("local_hash", "Error hashing local files", DiagnosticState.Error);
                yield break;
            }

            _localModFiles = localModFilesTask.Result;
            SyncPathModFiles localModFiles = _localModFiles;
            int localFileCount = localModFiles.Sum(kvp => kvp.Value.Count);

            Logger.LogDebug($"Hashed {localFileCount} local files");
            _uiService.UpdateDiagnosticStep("local_hash", $"Done — {localFileCount} files hashed", DiagnosticState.Done);

            VFS.WriteTextFile(LocalHashesPath, Json.Serialize(localModFiles));

            Logger.LogDebug("Requesting remote hashes...");
            _uiService.UpdateDiagnosticStep("remote_hash", "Fetching remote hashes...", DiagnosticState.InProgress);
            Task<Dictionary<string, Dictionary<string, ModFile>>> remoteHashesTask =
                _server.GetRemoteHashes(EnabledSyncPaths);
            yield return new WaitUntil(() => remoteHashesTask is { IsCompleted: true });
            try
            {
                Dictionary<string, Dictionary<string, ModFile>>? remoteHashes = remoteHashesTask.Result;
                if (remoteHashes == null)
                {
                    Logger.LogError("Remote hashes task returned null");
                    yield break;
                }

                _remoteModFiles = remoteHashes;
                WriteDiagDump("RemoteHashes_Raw.txt", _remoteModFiles, "Raw server response (before client-side filtering)");
                FilterRemoteModFiles(remoteExclusionRegex, localExclusionRegex);
                WriteDiagDump("RemoteHashes_Filtered.txt", _remoteModFiles, "After client-side FilterRemoteModFiles");

                int remoteFileCount = _remoteModFiles.Sum(kvp => kvp.Value.Count);
                _uiService.UpdateDiagnosticStep("remote_hash", $"Done — {remoteFileCount} files from server", DiagnosticState.Done);
            }
            catch (Exception e)
            {
                _uiService.UpdateDiagnosticStep("remote_hash", "Error fetching remote hashes", DiagnosticState.Error);
                Logger.LogError("Failed to get remote hashes");
                Logger.LogError($"  Exception Type: {e.GetType().FullName}");
                Logger.LogError($"  Message: {(string.IsNullOrEmpty(e.Message) ? "<empty>" : e.Message)}");

                if (e.InnerException != null)
                {
                    Logger.LogError($"  Inner Exception: {e.InnerException.GetType().FullName}");
                    Logger.LogError($"  Inner Message: {(string.IsNullOrEmpty(e.InnerException.Message) ? "<empty>" : e.InnerException.Message)}");

                    // Check for deeper nested exceptions
                    if (e.InnerException.InnerException != null)
                    {
                        Logger.LogError($"  Nested Exception: {e.InnerException.InnerException.GetType().FullName}");
                        Logger.LogError($"  Nested Message: {(string.IsNullOrEmpty(e.InnerException.InnerException.Message) ? "<empty>" : e.InnerException.InnerException.Message)}");
                    }
                }

                Logger.LogError($"  Stack Trace: {e.StackTrace}");

                string errorMsg = string.IsNullOrEmpty(e.Message) ? e.GetType().Name : e.Message;
                Chainloader.DependencyErrors.Add(
                    $"Could not load {Info.Metadata.Name} due to error requesting server mod list: {errorMsg}"
                );
                yield break;
            }

            Logger.LogDebug("Comparing local and remote files...");
            _uiService.UpdateDiagnosticStep("compare", "Comparing files...", DiagnosticState.InProgress);
            try
            {
                AnalyzeModFiles(localModFiles);

                int added = _addedFiles.Sum(kvp => kvp.Value.Count);
                int updated = _updatedFiles.Sum(kvp => kvp.Value.Count);
                int removed = _removedFiles.Sum(kvp => kvp.Value.Count);
                _uiService.UpdateDiagnosticStep("compare", $"Done — {added} added, {updated} updated, {removed} removed", DiagnosticState.Done);

                _uiService.SetDiagnosticShowFilesAction(() =>
                    _uiService.ShowFileComparisonWindow(_localModFiles, _remoteModFiles));

                if (_configService.AutoCloseDiagnostic.Value)
                {
                    _uiService.HideDiagnosticWindow();
                }
            }
            catch (Exception e)
            {
                _uiService.UpdateDiagnosticStep("compare", "Error comparing files", DiagnosticState.Error);
                Logger.LogError($"Failed to analyze mod files: {e.GetType().Name}: {e.Message}");
                Logger.LogError($"Stack trace: {e.StackTrace}");
                if (e.InnerException != null)
                {
                    Logger.LogError($"Inner exception: {e.InnerException.GetType().Name}: {e.InnerException.Message}");
                }
                Chainloader.DependencyErrors.Add(
                    $"Could not load {Info.Metadata.Name} due to error analyzing mod files: {e.Message}"
                );
                yield break;
            }
        }
    }

    /// <summary>
    ///     Removes excluded files from _remoteModFiles so they are never downloaded.
    ///     Remote exclusions always apply; local exclusions apply only on non-enforced paths.
    /// </summary>
    private void FilterRemoteModFiles(List<Regex> remoteExclusions, List<Regex> localExclusions)
    {
        int removedCount = 0;
        var filteredLog = new StringBuilder();
        filteredLog.AppendLine($"# FilterRemoteModFiles Diagnostic");
        filteredLog.AppendLine($"# Generated: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        filteredLog.AppendLine($"# Remote exclusion patterns ({remoteExclusions.Count}):");
        foreach (Regex r in remoteExclusions)
            filteredLog.AppendLine($"#   {r}");
        filteredLog.AppendLine($"# Local exclusion patterns ({localExclusions.Count}):");
        foreach (Regex r in localExclusions)
            filteredLog.AppendLine($"#   {r}");
        filteredLog.AppendLine($"# EnabledSyncPaths ({EnabledSyncPaths.Count}):");
        foreach (SyncPath sp in EnabledSyncPaths)
            filteredLog.AppendLine($"#   {sp.Path} (Enforced={sp.Enforced})");
        filteredLog.AppendLine($"# RemoteModFiles keys ({_remoteModFiles.Count}):");
        foreach (string key in _remoteModFiles.Keys)
            filteredLog.AppendLine($"#   '{key}' ({_remoteModFiles[key].Count} files)");
        filteredLog.AppendLine($"#");
        filteredLog.AppendLine($"# Removed files:");

        foreach (SyncPath syncPath in EnabledSyncPaths)
        {
            if (!_remoteModFiles.TryGetValue(syncPath.Path, out var files))
            {
                filteredLog.AppendLine($"# WARN: TryGetValue FAILED for syncPath '{syncPath.Path}'");
                continue;
            }

            List<string> keysToRemove = [];
            foreach (string filePath in files.Keys)
            {
                string normalized = filePath.Replace(@"\", "/");
                Regex? matchedRemote = remoteExclusions.FirstOrDefault(r => r.IsMatch(normalized));
                if (matchedRemote != null)
                {
                    keysToRemove.Add(filePath);
                    filteredLog.AppendLine($"REMOTE_EXCL | {filePath} | pattern: {matchedRemote}");
                    continue;
                }

                if (!syncPath.Enforced)
                {
                    Regex? matchedLocal = localExclusions.FirstOrDefault(r => r.IsMatch(normalized));
                    if (matchedLocal != null)
                    {
                        keysToRemove.Add(filePath);
                        filteredLog.AppendLine($"LOCAL_EXCL  | {filePath} | pattern: {matchedLocal}");
                    }
                }
            }

            foreach (string key in keysToRemove)
            {
                files.Remove(key);
                removedCount++;
            }
        }

        filteredLog.AppendLine($"#");
        filteredLog.AppendLine($"# Total removed: {removedCount}");

        try
        {
            File.WriteAllText(Path.Combine(NarcoNetDir, "FilterDiagnostic.txt"), filteredLog.ToString());
        }
        catch (Exception ex)
        {
            Logger.LogWarning($"Failed to write filter diagnostic: {ex.Message}");
        }

        if (removedCount > 0)
        {
            Logger.LogInfo($"Filtered {removedCount} excluded files from remote file list");
        }
    }

    /// <summary>
    ///     Writes a diagnostic dump of mod files to a text file for debugging.
    /// </summary>
    private static void WriteDiagDump(string fileName, SyncPathModFiles modFiles, string header)
    {
        try
        {
            string path = Path.Combine(NarcoNetDir, fileName);
            var sb = new StringBuilder();
            sb.AppendLine($"# {header}");
            sb.AppendLine($"# Generated: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
            sb.AppendLine($"# Format: [SyncPath] | [FilePath] | [Hash] | [Type]");
            sb.AppendLine($"# ─────────────────────────────────────────────────────────");

            int total = 0;
            foreach (var kvp in modFiles)
            {
                sb.AppendLine($"#");
                sb.AppendLine($"# SyncPath: {kvp.Key} ({kvp.Value.Count} entries)");

                foreach (var file in kvp.Value.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase))
                {
                    string type = file.Value.Directory ? "DIR" : "FILE";
                    string hash = file.Value.Directory ? "--" : file.Value.Hash;
                    sb.AppendLine($"{kvp.Key} | {file.Key} | {hash} | {type}");
                    total++;
                }
            }

            sb.AppendLine($"#");
            sb.AppendLine($"# Total: {total} entries");

            File.WriteAllText(path, sb.ToString());
            Logger.LogDebug($"Wrote diagnostic dump: {path} ({total} entries)");
        }
        catch (Exception ex)
        {
            Logger.LogWarning($"Failed to write diagnostic dump {fileName}: {ex.Message}");
        }
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cts.Dispose();
        }
    }
}
