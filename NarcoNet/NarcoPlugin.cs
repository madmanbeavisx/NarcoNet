using System.Collections;
using System.Diagnostics;
using System.Text.RegularExpressions;

using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using Comfort.Common;
using EFT.UI;
using NarcoNet.Models;
using NarcoNet.Services;
using NarcoNet.Utilities;
using NarcoNet.Utilities.Models;
using Newtonsoft.Json;
using SPT.Common.Utils;
using UnityEngine;
using static System.Diagnostics.Process;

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
    private static readonly string UpdaterPath = Path.Combine(Directory.GetCurrentDirectory(), "NarcoNet.Updater.exe");
    private static readonly string HeadlessUpdaterPath = Path.Combine(Directory.GetCurrentDirectory(), "NarcoNet.Headless.Updater.exe");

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
    private SyncPathModFiles _remoteModFiles = [];
    private List<string> _localExclusions = [];
    private List<string>? _optional;
    private List<string>? _required;
    private List<string>? _noRestart;
    private bool _pluginFinished;
    private long? _pendingSequence;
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
            // No downloads needed — safe to save sequence immediately
            if (_pendingSequence.HasValue)
            {
                _syncService.SaveSyncState(_pendingSequence.Value);
                _pendingSequence = null;
            }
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
                // Save sync state only after downloads complete successfully
                if (_pendingSequence.HasValue)
                {
                    _syncService.SaveSyncState(_pendingSequence.Value);
                    _pendingSequence = null;
                }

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
                    // Write the update manifest for the updater to process (use effectiveRemovedFiles
                    // so "keep deleted files" is respected by the updater too)
                    _syncService.WriteUpdateManifest(_addedFiles, _updatedFiles, _createdDirectories, effectiveRemovedFiles, EnabledSyncPaths, _configService.DeleteRemovedFiles.Value, PendingUpdatesDir, _remoteModFiles);

                    if (!_configService.IsHeadless())
                    {
                        _uiService.ShowRestartWindow(StartUpdaterProcess);
                    }
                    else
                    {
                        // Headless: apply restart-required updates in-process.
                        // Linux/Wine doesn't enforce mandatory file locks, so overwriting
                        // loaded DLLs is safe — the current process keeps the old inodes
                        // and the next start picks up the new files.
                        ApplyPendingUpdatesInProcess();
                    }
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
    ///     Applies pending updates in-process for headless mode.
    ///     Reads the update manifest written by WriteUpdateManifest and executes
    ///     all operations (copy, mkdir, delete, move) directly, then exits.
    /// </summary>
    private void ApplyPendingUpdatesInProcess()
    {
        Logger.LogInfo("Applying restart-required updates in-process (headless mode)...");

        string gameRoot = Directory.GetCurrentDirectory();
        string manifestPath = Path.Combine(NarcoNetDir, "UpdateManifest.json");

        try
        {
            if (File.Exists(manifestPath))
            {
                string json = File.ReadAllText(manifestPath);
                UpdateManifest? manifest = JsonConvert.DeserializeObject<UpdateManifest>(json);

                if (manifest?.Operations != null)
                {
                    Logger.LogDebug($"Applying {manifest.Operations.Count} operations from manifest");

                    foreach (UpdateOperation op in manifest.Operations)
                    {
                        try
                        {
                            switch (op.Type)
                            {
                                case OperationType.CopyFile when op.Source != null && op.Destination != null:
                                {
                                    string src = Path.Combine(PendingUpdatesDir, op.Source);
                                    string dst = Path.Combine(gameRoot, op.Destination);
                                    string? dstDir = Path.GetDirectoryName(dst);
                                    if (!string.IsNullOrEmpty(dstDir) && !Directory.Exists(dstDir))
                                        Directory.CreateDirectory(dstDir);
                                    try
                                    {
                                        File.Copy(src, dst, true);
                                    }
                                    catch (IOException)
                                    {
                                        // File has a user-mapped section (loaded DLL) —
                                        // rename it out of the way, then copy the new version.
                                        // The running process keeps the old content via the renamed file.
                                        string backup = dst + ".narconet_old";
                                        if (File.Exists(backup)) File.Delete(backup);
                                        File.Move(dst, backup);
                                        File.Copy(src, dst);
                                        Logger.LogDebug($"Replaced locked file via rename: {op.Destination}");
                                    }
                                    Logger.LogDebug($"Copied: {op.Destination}");
                                    break;
                                }
                                case OperationType.CreateDirectory when op.Destination != null:
                                    Directory.CreateDirectory(Path.Combine(gameRoot, op.Destination));
                                    Logger.LogDebug($"Created directory: {op.Destination}");
                                    break;
                                case OperationType.DeleteFile when op.Destination != null:
                                {
                                    string target = Path.Combine(gameRoot, op.Destination);
                                    if (File.Exists(target))
                                    {
                                        File.Delete(target);
                                        Logger.LogDebug($"Deleted: {op.Destination}");
                                    }
                                    break;
                                }
                                case OperationType.MoveFile when op.Source != null && op.Destination != null:
                                {
                                    string src = Path.Combine(gameRoot, op.Source);
                                    string dst = Path.Combine(gameRoot, op.Destination);
                                    string? dstDir = Path.GetDirectoryName(dst);
                                    if (!string.IsNullOrEmpty(dstDir) && !Directory.Exists(dstDir))
                                        Directory.CreateDirectory(dstDir);
                                    File.Move(src, dst);
                                    Logger.LogDebug($"Moved: {op.Source} -> {op.Destination}");
                                    break;
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Logger.LogError($"Failed to apply operation {op.Type} for {op.Destination}: {ex.Message}");
                        }
                    }
                }

                // Write PreviousSync.json from the manifest's RemoteSyncData
                if (manifest?.RemoteSyncData != null)
                {
                    File.WriteAllText(PreviousSyncPath, JsonConvert.SerializeObject(manifest.RemoteSyncData));
                    Logger.LogDebug("PreviousSync.json updated from manifest");
                }

                File.Delete(manifestPath);
            }

            // Clean up staging directory
            if (Directory.Exists(PendingUpdatesDir))
                Directory.Delete(PendingUpdatesDir, true);

            // Clean up removed files manifest if it exists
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
    ///     Starts the external updater process to apply pending updates and restart the game
    /// </summary>
    private void StartUpdaterProcess()
    {
        string updaterExe = _configService.IsHeadless() ? HeadlessUpdaterPath : UpdaterPath;

        Logger.LogInfo($"Starting updater: {updaterExe} {GetCurrentProcess().Id}");
        ProcessStartInfo updaterStartInfo = new()
        {
            FileName = updaterExe,
            Arguments = GetCurrentProcess().Id.ToString(),
            UseShellExecute = false,
            CreateNoWindow = true
        };

        new Process { StartInfo = updaterStartInfo }.Start();
        Application.Quit();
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
                yield break;
            }

            SyncPathModFiles localModFiles = localModFilesTask.Result;

            Logger.LogDebug($"Hashed {localModFiles.Sum(kvp => kvp.Value.Count)} local files");

            VFS.WriteTextFile(LocalHashesPath, Json.Serialize(localModFiles));

            // Try incremental sync first
            Logger.LogDebug("Checking for incremental sync support...");
            ClientSyncState? syncState = _syncService.LoadSyncState();
            bool useIncrementalSync = false;

            if (syncState != null)
            {
                Logger.LogDebug($"Found sync state at sequence {syncState.LastSequence} from {syncState.LastSyncTime}");
                
                // Get current server sequence
                Task<long> currentSeqTask = _server.GetCurrentSequence();
                yield return new WaitUntil(() => currentSeqTask.IsCompleted);
                
                if (!currentSeqTask.IsFaulted && currentSeqTask.Result > syncState.LastSequence)
                {
                    Logger.LogDebug($"Server has new changes (sequence {currentSeqTask.Result})");
                    
                    // Get incremental changes
                    Task<ChangesResponse> changesTask = _server.GetChangesSince(syncState.LastSequence);
                    yield return new WaitUntil(() => changesTask.IsCompleted);
                    
                    if (!changesTask.IsFaulted)
                    {
                        ChangesResponse changes = changesTask.Result;
                        Logger.LogInfo($"Using incremental sync: {changes.Changes.Count} changes since last sync");
                        
                        // Apply incremental changes
                        Task<(SyncPathFileList, SyncPathFileList, SyncPathFileList)> applyTask =
                            _syncService.ApplyIncrementalChangesAsync(changes, EnabledSyncPaths,
                                localModFiles, remoteExclusionRegex, localExclusionRegex, _cts.Token);
                        yield return new WaitUntil(() => applyTask.IsCompleted);
                        
                        if (!applyTask.IsFaulted)
                        {
                            (_addedFiles, _updatedFiles, _removedFiles) = applyTask.Result;

                            // Create empty directories list for incremental sync
                            _createdDirectories = EnabledSyncPaths.ToDictionary(
                                sp => sp.Path,
                                _ => new List<string>()
                            );

                            useIncrementalSync = true;

                            // Store sequence to save AFTER downloads complete successfully
                            _pendingSequence = changes.CurrentSequence;

                            // Still need remote mod files for WriteNarcoNetData
                            Logger.LogDebug("Requesting remote hashes for state persistence...");
                            Task<Dictionary<string, Dictionary<string, ModFile>>> remoteHashesTask =
                                _server.GetRemoteHashes(EnabledSyncPaths);
                            yield return new WaitUntil(() => remoteHashesTask.IsCompleted);
                            
                            if (!remoteHashesTask.IsFaulted)
                            {
                                _remoteModFiles = remoteHashesTask.Result;
                                FilterRemoteModFiles(remoteExclusionRegex, localExclusionRegex);

                                // Verify enforced files exist locally; re-download missing ones
                                VerifyLocalFiles(localModFiles);
                            }
                        }
                        else
                        {
                            Logger.LogWarning($"Failed to apply incremental changes, falling back to full sync: {applyTask.Exception?.Message}");
                        }
                    }
                    else
                    {
                        Logger.LogWarning($"Failed to get incremental changes, falling back to full sync: {changesTask.Exception?.Message}");
                    }
                }
                else if (currentSeqTask.Result == syncState.LastSequence)
                {
                    Logger.LogInfo("No changes on server since last sync");
                    _addedFiles = EnabledSyncPaths.ToDictionary(sp => sp.Path, _ => new List<string>());
                    _updatedFiles = EnabledSyncPaths.ToDictionary(sp => sp.Path, _ => new List<string>());
                    _removedFiles = EnabledSyncPaths.ToDictionary(sp => sp.Path, _ => new List<string>());
                    _createdDirectories = EnabledSyncPaths.ToDictionary(sp => sp.Path, _ => new List<string>());
                    useIncrementalSync = true;
                    
                    // Still need remote mod files
                    Task<Dictionary<string, Dictionary<string, ModFile>>> remoteHashesTask =
                        _server.GetRemoteHashes(EnabledSyncPaths);
                    yield return new WaitUntil(() => remoteHashesTask.IsCompleted);
                    if (!remoteHashesTask.IsFaulted)
                    {
                        _remoteModFiles = remoteHashesTask.Result;
                        FilterRemoteModFiles(remoteExclusionRegex, localExclusionRegex);

                        // Verify enforced files exist locally; re-download missing ones
                        VerifyLocalFiles(localModFiles);
                    }
                }
            }
            else
            {
                Logger.LogDebug("No sync state found, will perform full sync");
            }

            // Fall back to full hash comparison if incremental sync not available/failed
            if (!useIncrementalSync)
            {
                Logger.LogDebug("Performing full sync (requesting remote hashes)...");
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
                    FilterRemoteModFiles(remoteExclusionRegex, localExclusionRegex);
                }
                catch (Exception e)
                {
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
                try
                {
                    AnalyzeModFiles(localModFiles);
                }
                catch (Exception e)
                {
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
                
                // Store sequence to save AFTER downloads complete successfully
                Task<long> seqTask = _server.GetCurrentSequence();
                yield return new WaitUntil(() => seqTask.IsCompleted);
                if (!seqTask.IsFaulted)
                {
                    _pendingSequence = seqTask.Result;
                    Logger.LogDebug($"Will save sync state at sequence {seqTask.Result} after successful download");
                }
            }

            // Process updates regardless of sync method
            if (useIncrementalSync && UpdateCount > 0)
            {
                Logger.LogDebug("Processing incremental updates...");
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
            else if (useIncrementalSync && UpdateCount == 0)
            {
                // No downloads needed — safe to save sequence immediately
                if (_pendingSequence.HasValue)
                {
                    _syncService.SaveSyncState(_pendingSequence.Value);
                    _pendingSequence = null;
                }
                _syncService.WriteNarcoNetData(_remoteModFiles, _removedFiles, EnabledSyncPaths, _configService.DeleteRemovedFiles.Value);
            }
        }
    }

    /// <summary>
    ///     Verifies that all remote files exist locally with matching hashes.
    ///     Missing files are added to _addedFiles, hash-mismatched files to _updatedFiles.
    ///     This catches local-side drift (deleted, corrupted, or stale files) that
    ///     incremental sync wouldn't detect since it only consults the server changelog.
    /// </summary>
    private void VerifyLocalFiles(SyncPathModFiles localModFiles)
    {
        int missingCount = 0;
        int mismatchCount = 0;

        foreach (SyncPath syncPath in EnabledSyncPaths)
        {
            if (!_remoteModFiles.TryGetValue(syncPath.Path, out var remoteFiles))
            {
                continue;
            }

            localModFiles.TryGetValue(syncPath.Path, out var localFiles);

            foreach (var (filePath, remoteModFile) in remoteFiles)
            {
                if (remoteModFile.Directory) continue;

                // Find local file (case-insensitive)
                string? localKey = localFiles?.Keys.FirstOrDefault(
                    k => string.Equals(k, filePath, StringComparison.OrdinalIgnoreCase));

                if (localKey == null)
                {
                    // File missing locally
                    if (!_addedFiles[syncPath.Path].Contains(filePath, StringComparer.OrdinalIgnoreCase))
                    {
                        _addedFiles[syncPath.Path].Add(filePath);
                        missingCount++;
                        Logger.LogWarning($"File missing locally, will re-download: {filePath}");
                    }
                }
                else if (!string.IsNullOrEmpty(remoteModFile.Hash) &&
                         localFiles![localKey].Hash != remoteModFile.Hash)
                {
                    // File exists but hash doesn't match
                    if (!_updatedFiles[syncPath.Path].Contains(filePath, StringComparer.OrdinalIgnoreCase))
                    {
                        _updatedFiles[syncPath.Path].Add(filePath);
                        mismatchCount++;
                        Logger.LogWarning($"File hash mismatch, will re-download: {filePath}");
                    }
                }
            }
        }

        if (missingCount > 0 || mismatchCount > 0)
        {
            Logger.LogInfo($"Local drift detected: {missingCount} missing, {mismatchCount} hash-mismatched files will be re-downloaded");
        }
    }

    /// <summary>
    ///     Removes excluded files from _remoteModFiles so they are never downloaded.
    ///     Remote exclusions always apply; local exclusions apply only on non-enforced paths.
    /// </summary>
    private void FilterRemoteModFiles(List<Regex> remoteExclusions, List<Regex> localExclusions)
    {
        int removedCount = 0;

        foreach (SyncPath syncPath in EnabledSyncPaths)
        {
            if (!_remoteModFiles.TryGetValue(syncPath.Path, out var files))
                continue;

            List<string> keysToRemove = files.Keys
                .Where(filePath =>
                    Sync.IsExcluded(remoteExclusions, filePath) ||
                    (!syncPath.Enforced && Sync.IsExcluded(localExclusions, filePath)))
                .ToList();

            foreach (string key in keysToRemove)
            {
                files.Remove(key);
                removedCount++;
            }
        }

        if (removedCount > 0)
        {
            Logger.LogDebug($"Filtered {removedCount} excluded files from remote file list");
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
