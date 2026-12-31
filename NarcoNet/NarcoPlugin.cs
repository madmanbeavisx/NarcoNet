using System.Collections;
using System.Text;
using System.Text.RegularExpressions;

using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Comfort.Common;
using EFT.UI;
using NarcoNet.Services;
using NarcoNet.Settings;
using NarcoNet.UI;
using NarcoNet.Utilities;
using NarcoNet.Utilities.Settings;
using SPTushonka.Common.Http;
using UnityEngine;

namespace NarcoNet;

using SyncPathFileList = Dictionary<string, List<string>>;
using SyncPathModFiles = Dictionary<string, Dictionary<string, ModFile>>;

/// <summary>
///     Main NarcoNet client plugin that coordinates file synchronization between SPT server and client.
///
///     An IL2CPP plugin is not a Unity object, so <see cref="NarcoBehaviour"/> is the component that
///     passes Unity's callbacks on to it.
/// </summary>
[BepInPlugin(NarcoNetConstants.PluginGuid, NarcoNetConstants.PluginDisplayName, NarcoNetVersion.Version)]
public class NarcoPlugin : BasePlugin
{
    // Static paths
    private static readonly string NarcoNetDir = Path.Combine(Directory.GetCurrentDirectory(), NarcoNetConstants.DataDirectoryName);
    private static readonly string PendingUpdatesDir = Path.Combine(NarcoNetDir, NarcoNetConstants.PendingUpdatesDirectoryName);
    // Kept beside PendingUpdates/ rather than inside it — the staging directory is a literal mirror
    // of the game root and everything in it gets copied out verbatim.
    private static readonly string PendingManifestPath = Path.Combine(NarcoNetDir, "PendingUpdates.json");
    private static readonly string LocalHashesPath = Path.Combine(NarcoNetDir, "LocalHashes.json");
    private static readonly string LocalExclusionsPath = Path.Combine(NarcoNetDir, "Exclusions.json");
    // Shared with the standalone client, which reads and writes the same file.
    private static readonly string InstalledFilesPath = Path.Combine(NarcoNetDir, "InstalledFiles.json");
    // Shared as well.
    private static readonly string DeliveredPath = Path.Combine(NarcoNetDir, "Delivered.json");
    public static readonly ManualLogSource Logger = BepInEx.Logging.Logger.CreateLogSource(NarcoNetConstants.ProductName);

    private readonly BepInPlugin _metadata = MetadataHelper.GetMetadata(typeof(NarcoPlugin));

    // Services. Created in Start, not before: see CreateServices.
    private IClientUIService _uiService = null!;
    private IClientConfigService _configService = null!;
    private IClientSyncService _syncService = null!;
    private ProfileSelection _profile;
    private IClientInitializationService _initService = null!;
    private ServerModule _server = null!;

    // State
    private SyncPathFileList _addedFiles = [];
    private SyncPathFileList _updatedFiles = [];
    private SyncPathFileList _removedFiles = [];
    private SyncPathFileList _createdDirectories = [];
    private SyncPathModFiles _localModFiles = [];
    private SyncPathModFiles _remoteModFiles = [];
    private List<string> _localExclusions = [];

    /// <summary>
    ///     What NarcoNet installed here last time, which is the only thing that can tell one of the
    ///     player's own mods from one NarcoNet put there. See <see cref="InstalledFiles"/>.
    /// </summary>
    private InstalledFiles _installed = new();

    /// <summary>What each server gave this player once, and what came through a group.</summary>
    private Delivered _delivered = new();

    /// <summary>False when there was a record of that and it was damaged.</summary>
    private bool _deliveredReadable = true;

    /// <summary>Sync paths being taken out this run: unticked by the player, or retired by the server.</summary>
    private List<SyncPath> _uninstalling = [];

    /// <summary>
    ///     The server's exclusions for this session. Kept because a staged update records them, so it
    ///     can be applied at the next start without asking the server again.
    /// </summary>
    private List<string> _remoteExclusions = [];

    private List<string>? _optional;
    private List<string>? _required;
    private List<string>? _noRestart;
    private volatile bool _pluginFinished;

    /// <summary>
    ///     Set to close the game at the next frame. A sync finishes on a worker thread, and Unity may
    ///     only be called from its own.
    /// </summary>
    private volatile bool _quitRequested;

    /// <summary>How often to look for settings that mods add while the game runs.</summary>
    private const float SettingsCheckSeconds = 5f;

    /// <summary>
    ///     The folder with BepInEx in it, found as the patcher finds it: the two share their files, also
    ///     when the game was started from somewhere else.
    /// </summary>
    private static readonly string SettingsRoot =
        Path.GetDirectoryName(BepInEx.Paths.BepInExRootPath) ?? Directory.GetCurrentDirectory();

    private readonly SettingsKeeper _settings = new(SettingsRoot, LoadedMods, Logger.LogInfo);
    private float _nextSettingsCheck;

    /// <summary>The SPT Server Manager whose own settings plugin this server's settings replace.</summary>
    private string? _oldSettingsManager;

    /// <summary>Set when this run brought other values for settings, which some mods only read at their start.</summary>
    private volatile bool _settingsNeedRestart;

    /// <summary>The scene component this plugin runs on. Null until <see cref="Load"/>.</summary>
    private NarcoBehaviour? _behaviour;
    private CancellationTokenSource _cts = new();
    private const string NarcoNetOldExtension = NarcoNetConstants.OldExtension;

    /// <summary>
    ///     How long to wait for the game's own UI before giving up. Generous — slow machines and big
    ///     mod lists take a while — but finite, so a broken plugin cannot hang NarcoNet forever.
    /// </summary>
    private const float GameUiWaitTimeoutSeconds = 300f;

    /// <summary>
    ///     Moves the settings file left behind by the old plugin GUID into place.
    ///
    ///     Correcting the GUID renames the config file BepInEx derives from it, orphaning the
    ///     settings every existing install already has.
    ///
    ///     In the static constructor because type initialization runs before the first instance, the
    ///     last moment ahead of BasePlugin opening the ConfigFile under the new name.
    /// </summary>
    static NarcoPlugin()
    {
        try
        {
            string legacyConfig = Path.Combine(BepInEx.Paths.ConfigPath, NarcoNetConstants.LegacyClientPluginGuid + ".cfg");
            string currentConfig = Path.Combine(BepInEx.Paths.ConfigPath, NarcoNetConstants.PluginGuid + ".cfg");

            if (File.Exists(legacyConfig) && !File.Exists(currentConfig))
            {
                File.Move(legacyConfig, currentConfig);
                Logger.LogInfo($"Moved settings from {Path.GetFileName(legacyConfig)} to {Path.GetFileName(currentConfig)} after the plugin GUID was corrected.");
            }
        }
        catch (Exception ex)
        {
            // Settings back at their defaults is survivable; refusing to load is not.
            Logger.LogWarning($"Could not move the old settings file, settings start at their defaults: {ex.Message}");
        }
    }

    /// <summary>
    ///     BepInEx entry point - puts the component that drives this plugin into the scene
    /// </summary>
    public override void Load()
    {
        NarcoBehaviour.Plugin = this;
        _behaviour = AddComponent<NarcoBehaviour>();
        IL2CPPChainloader.Instance.Finished += KeepStoredSettings;
    }

    /// <summary>
    ///     Holds the server's settings from the start, before the server has answered. Finds the rules in
    ///     the way the patcher does.
    /// </summary>
    private void KeepStoredSettings()
    {
        try
        {
            if (LaunchArguments.Read(Environment.GetCommandLineArgs()) is { Address: { } address, Player: { } player }
                && StoredRules.Load(Path.Combine(SettingsRoot, NarcoNetConstants.DataDirectoryName, StoredRules.FileName), Logger.LogWarning, out _).ServerAt(address) is { } server)
            {
                _settings.Begin(server, player);
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning($"The server's settings are not held until the next sync: {ex.Message}");
        }
    }

    private static IReadOnlyList<ModSettings> LoadedMods() =>
    [
        .. from mod in IL2CPPChainloader.Instance.Plugins.Values
        let plugin = mod.Instance as BasePlugin
        where plugin is not null
        let file = Path.GetRelativePath(BepInEx.Paths.ConfigPath, plugin.Config.ConfigFilePath).Replace('\\', '/')
        select new ModSettings(mod.Metadata.Name, file, plugin.Config),
    ];

    /// <summary>Applies the settings the server sent. Nothing here may keep the files from syncing.</summary>
    private void TakeSettings(Task<SettingRules?> answer)
    {
        try
        {
            if (answer.Result is not { } rules || _server.ServerId.Length == 0)
            {
                return;
            }

            _oldSettingsManager = rules.TakesOver;
            if (_settings.Take(_server.ServerId, RequestHandler.Host, RequestHandler.SessionId, rules))
            {
                _settingsNeedRestart = true;
            }

            if (rules.Settings.Any(rule => rule.Value is not null)
                && !File.Exists(Path.Combine(SettingsRoot, NarcoNetConstants.PatcherFile)))
            {
                Logger.LogWarning(
                    $"'{NarcoNetConstants.PatcherFile}' is missing. Mods that read their settings only at their start "
                    + "may miss a change the server makes. Install NarcoNet's client files again to get it.");
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning($"The server's settings were not applied: {(ex.InnerException ?? ex).Message}");
        }
    }

    /// <summary>
    ///     Ends a run that needs no restart for its files, but may need one for settings.
    /// </summary>
    private void FinishRun()
    {
        _pluginFinished = true;
        if (!_settingsNeedRestart)
        {
            return;
        }

        _settingsNeedRestart = false;
        if (_configService.IsHeadless())
        {
            Logger.LogWarning("The server changed settings of mods here, restarting.");
            RequestQuit();
            return;
        }

        _uiService.ShowRestartWindow(
            RequestQuit, "The server changed some of your mod settings.\nPlease restart your game to continue.");
    }

    /// <summary>
    ///     Creates the services.
    ///
    ///     On the first frame rather than while loading, because the profile depends on whether the
    ///     Fika headless plugin is present and BepInEx may load that one after this.
    /// </summary>
    private void CreateServices()
    {
        // Everything below writes here, and on a first run nothing has made it yet.
        Directory.CreateDirectory(NarcoNetDir);

        _uiService = new ClientUIService();
        _configService = new ClientConfigService();

        // Resolved before the first request: the profile has to be on every call, including the
        // very first one, or the server describes this client as something it is not.
        _profile = _configService.ResolveProfile();
        _server = new ServerModule(_metadata.Version.ToString(), _profile.Name, RequestHandler.SessionId);
        _syncService = new ClientSyncService(Logger, _server);
        _initService = new ClientInitializationService();
    }

    private int UpdateCount =>
        _syncService.GetUpdateCount(
            _addedFiles,
            _updatedFiles,
            _removedFiles,
            _createdDirectories,
            ProcessedSyncPaths,
            _configService.DeleteRemovedFiles.Value
        );

    private List<SyncPath> EnabledSyncPaths => _configService.EnabledSyncPaths;

    /// <summary>
    ///     Everything this run's comparison spans: paths kept in step, plus paths on the way out.
    ///
    ///     A path being uninstalled contributes only removals, but it has to be in every list the
    ///     apply phase walks or those removals are computed and then never carried out.
    /// </summary>
    private List<SyncPath> ProcessedSyncPaths =>
        _uninstalling.Count == 0 ? EnabledSyncPaths : [.. EnabledSyncPaths, .. _uninstalling];

    private bool SilentMode =>
        _syncService.IsSilentMode(
            _addedFiles,
            _updatedFiles,
            _removedFiles,
            _createdDirectories,
            ProcessedSyncPaths,
            _configService.DeleteRemovedFiles.Value,
            _configService.IsHeadless()
        );

    private bool NoRestartMode =>
        !_syncService.IsRestartRequired(
            _addedFiles,
            _updatedFiles,
            _removedFiles,
            _createdDirectories,
            ProcessedSyncPaths,
            _configService.DeleteRemovedFiles.Value
        );

    private List<string> Optional =>
        _optional ??= ProcessedSyncPaths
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
        _required ??= ProcessedSyncPaths
            .Where(syncPath => syncPath.Enforced)
            .SelectMany(syncPath =>
                _addedFiles[syncPath.Path]
                    .Select(file => $"ADDED {file} [enforced]")
                    .Concat(_updatedFiles[syncPath.Path].Select(file => $"UPDATED {file} [enforced]"))
                    .Concat(_removedFiles[syncPath.Path].Select(file => $"REMOVED {file} [enforced]"))
                    .Concat(_createdDirectories[syncPath.Path].Select(file => $@"CREATED {file}\ [enforced]"))
            )
            .ToList();

    private List<string> NoRestart =>
        _noRestart ??= ProcessedSyncPaths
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
    private SyncPathFileList FilterEnforcedRemovals() => EnforcedOnly(_removedFiles);

    /// <summary>
    ///     The changes on paths the player has no say over. The others stay in it, empty, since the
    ///     apply phase looks up every path.
    /// </summary>
    private SyncPathFileList EnforcedOnly(SyncPathFileList changes) =>
        ProcessedSyncPaths.ToDictionary(
            sp => sp.Path,
            sp => sp.Enforced ? changes[sp.Path] : [],
            StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     Unity lifecycle - creates the services, registers the console command and starts the sync
    /// </summary>
    internal void Start()
    {
        CreateServices();
        RegisterConsoleCommand();
        StartSync();
    }

    private void StartSync() => _behaviour!.StartCoroutine(StartPlugin());

    /// <summary>
    ///     Registers <c>narconet</c> in the game console, which runs the sync again. Never worth
    ///     losing the sync itself over.
    /// </summary>
    private void RegisterConsoleCommand()
    {
        try
        {
            ConsoleScreen.Processor.RegisterCommand(
                "narconet",
                () =>
                {
                    ConsoleScreen.Log("Checking for updates.");
                    StartSync();
                }
            );
        }
        catch (Exception ex)
        {
            Logger.LogWarning($"Could not register the 'narconet' console command: {ex.Message}");
        }
    }

    /// <summary>Close the game, from any thread.</summary>
    private void RequestQuit() => _quitRequested = true;

    /// <summary>
    ///     Record why this plugin stopped, the way BepInEx records a plugin it could not load, and in
    ///     the log, which is where a player will look.
    /// </summary>
    private static void ReportFailure(string message)
    {
        Logger.LogError(message);
        IL2CPPChainloader.Instance?.DependencyErrors.Add(message);
    }

    /// <summary>
    ///     Unity lifecycle - handles UI visibility management
    /// </summary>
    internal void Update()
    {
        if (_quitRequested)
        {
            _quitRequested = false;
            Application.Quit();
            return;
        }

        if (Time.realtimeSinceStartup >= _nextSettingsCheck)
        {
            _nextSettingsCheck = Time.realtimeSinceStartup + SettingsCheckSeconds;
            _settings.LookAgain();
        }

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
    internal void OnGUI()
    {
        _uiService.DrawWindows();
    }

    /// <summary>
    ///     Which sync paths are being taken out this run.
    ///
    ///     Two ways in. The server retired one, advertising it deliberately empty; or the player
    ///     unticked one NarcoNet has synced before, so the server is no longer asked about it. A
    ///     path NarcoNet has never synced is in neither list: there is nothing of ours under it, and
    ///     a mod the player installed by hand is not ours to remove just because it is offered now.
    /// </summary>
    private List<SyncPath> ResolveUninstalling(List<SyncPath> syncPaths)
    {
        var enabled = new HashSet<string>(
            EnabledSyncPaths.Select(sp => sp.Path), StringComparer.OrdinalIgnoreCase);

        return syncPaths
            .Where(sp => sp.Retired || (!enabled.Contains(sp.Path) && _installed.Knows(sp.Path)))
            .ToList();
    }

    /// <summary>The uninstall set for this run, or null when nothing is being taken out.</summary>
    private Sync.UninstallSet? UninstallSet()
    {
        if (_uninstalling.Count == 0)
        {
            return null;
        }

        return new Sync.UninstallSet(
            new HashSet<string>(_uninstalling.Select(sp => sp.Path), StringComparer.OrdinalIgnoreCase),
            (syncPath, file) => syncPath is ListingRules.GroupPath or ListingRules.OldSettingsPath || _installed.Owns(syncPath, file));
    }

    /// <summary>
    ///     Bring the installed-files record in line with what this install now holds.
    ///
    ///     Called only once the sync has finished, so a run that failed partway leaves the previous
    ///     record standing rather than claiming files it never installed.
    /// </summary>
    /// <param name="fetched">The files this run downloaded, which leaves out any the player declined.</param>
    private void SaveInstalledRecord(IReadOnlySet<string> fetched)
    {
        foreach (SyncPath syncPath in ProcessedSyncPaths)
        {
            bool uninstalled = _uninstalling.Any(sp =>
                string.Equals(sp.Path, syncPath.Path, StringComparison.OrdinalIgnoreCase));

            if (uninstalled)
            {
                // Only forget it once nothing of ours is left. A removal the deletion policy held
                // back is still ours, and forgetting it would strand those files for good.
                if (_configService.DeleteRemovedFiles.Value || syncPath.Enforced)
                {
                    _installed.Forget(syncPath.Path);
                }

                continue;
            }

            if (_remoteModFiles.TryGetValue(syncPath.Path, out Dictionary<string, ModFile>? files))
            {
                _installed.Set(syncPath.Path, files.Keys);
            }
        }

        InstalledFiles.Save(InstalledFilesPath, _installed, Logger.LogWarning);

        if (_server.ServerId.Length > 0)
        {
            ListingRules.Note(_remoteModFiles, fetched, _delivered, _server.ServerId, _server.PlayerKnown, IsOnDisk);
            Delivered.Save(DeliveredPath, _delivered, Logger.LogWarning);
        }
    }

    /// <summary>
    ///     Read what this player was given before.
    /// </summary>
    /// <returns>The exclusions to sync with, which depend on it.</returns>
    private List<string> LoadDelivered(List<string> served)
    {
        // An older server has neither groups nor first-time files, and nothing to keep a record under.
        if (_server.ServerId.Length == 0)
        {
            return served;
        }

        _delivered = Delivered.Load(DeliveredPath, Logger.LogWarning, out _deliveredReadable);

        return ListingRules.Exclusions(served, _delivered, _server.ServerId, _server.PlayerKnown);
    }

    /// <summary>
    ///     Apply the rules for first-time and group files to both listings, and queue the removal of
    ///     what came through a group this player has left.
    /// </summary>
    /// <summary>The server's exclusions together with the files that are never synced.</summary>
    private static List<Regex> WithOwnFiles(List<string> exclusions) =>
        exclusions
            .Prepend(NarcoNetConstants.DataDirectoryName + "/")
            .Concat(NarcoNetConstants.PluginSettingsFiles)
            .Concat(NarcoNetConstants.SptClientFiles)
            .Select(Glob.CreateNoEnd)
            .ToList();

    private void ApplyListingRules(IReadOnlyCollection<string> switchedOff)
    {
        // An older server has neither kind of file, and nothing to keep a record under.
        if (_server.ServerId.Length == 0)
        {
            return;
        }

        List<string> lost = ListingRules.Apply(
            _localModFiles, _remoteModFiles, _delivered, _server.ServerId, _server.PlayerKnown, _deliveredReadable, IsOnDisk, switchedOff);

        if (lost.Count > 0)
        {
            Logger.LogInfo($"NarcoNet: removing {lost.Count} file(s) that are only for a group you are no longer in.");
            TakeOut(ListingRules.GroupPath, "Mods you no longer have access to", lost);
        }

        if (_oldSettingsManager is null)
        {
            return;
        }

        // A file that is excluded cannot be removed, so it counts as one that stays.
        IReadOnlyList<string> old = ServerSettingsTakeover.FilesToRemove(Directory.GetCurrentDirectory(), _oldSettingsManager,
            file => ListingRules.MayBeListed(_remoteModFiles, switchedOff, file) || !IsOnDisk(file));
        if (old.Count > 0)
        {
            Logger.LogInfo("NarcoNet: removing Server Settings, which is now part of NarcoNet.");
            TakeOut(ListingRules.OldSettingsPath, "Server Settings (now part of NarcoNet)", old);
        }
    }

    private void TakeOut(string standIn, string name, IReadOnlyCollection<string> files)
    {
        // Taken out the way a retired path is: enforced, so it does not depend on whether this player
        // lets NarcoNet delete files, and exempt from the guard against emptied paths.
        _uninstalling.Add(new SyncPath(standIn, name, Enforced: true));
        ListingRules.TakeOut(_localModFiles, standIn, files);
    }

    /// <summary>
    ///     An excluded file counts as absent. Its removal would be refused, and asking for it again
    ///     on every start would have a raid host restart forever.
    /// </summary>
    private bool IsOnDisk(string file) =>
        InstallPath.TryResolve(Directory.GetCurrentDirectory(), file, out string fullPath)
        && File.Exists(fullPath)
        && !Sync.IsExcluded(_syncService.Exclusions, file);

    /// <summary>
    ///     Analyzes differences between local and remote files, then shows update UI or silently syncs
    /// </summary>
    private void AnalyzeModFiles(SyncPathModFiles localModFiles)
    {
        _syncService.AnalyzeModFiles(
            localModFiles,
            _remoteModFiles,
            ProcessedSyncPaths,
            out _addedFiles,
            out _updatedFiles,
            out _removedFiles,
            out _createdDirectories,
            UninstallSet()
        );

        // Kept from an earlier run in this session, if the player started one from the console.
        _optional = _required = _noRestart = null;

        if (UpdateCount <= 0)
        {
            // Nothing to do, but the record still has to be written. An install that upgraded to
            // this version already in step would otherwise never get one, and every later untick
            // would find nothing it was allowed to remove.
            SaveInstalledRecord(new HashSet<string>());
            FinishRun();
            return;
        }
        if (SilentMode)
        {
            Task.Run(() => SyncMods(_addedFiles, _updatedFiles, _createdDirectories, _removedFiles));
        }
        else
        {
            _uiService.ShowUpdateWindow(
                Optional,
                Required,
                (keepDeletedFiles) => Task.Run(() => SyncMods(
                    _addedFiles, _updatedFiles, _createdDirectories,
                    keepDeletedFiles ? FilterEnforcedRemovals() : _removedFiles)),
                Required.Count != 0 && Optional.Count == 0 ? null : SkipUpdatingMods,
                HasRemovableFiles
            );
        }
    }

    /// <summary>
    ///     Handles user skipping optional updates - only syncs enforced changes
    /// </summary>
    private void SkipUpdatingMods()
    {
        SyncPathFileList enforcedAddedFiles = EnforcedOnly(_addedFiles);
        SyncPathFileList enforcedUpdatedFiles = EnforcedOnly(_updatedFiles);
        SyncPathFileList enforcedCreatedDirectories = EnforcedOnly(_createdDirectories);
        SyncPathFileList enforcedRemovedFiles = FilterEnforcedRemovals();

        if (
            enforcedAddedFiles.Values.Any(files => files.Count != 0)
            || enforcedUpdatedFiles.Values.Any(files => files.Count != 0)
            || enforcedCreatedDirectories.Values.Any(files => files.Count != 0)
            || enforcedRemovedFiles.Values.Any(files => files.Count != 0)
        )
        {
            Task.Run(() => SyncMods(enforcedAddedFiles, enforcedUpdatedFiles, enforcedCreatedDirectories, enforcedRemovedFiles));
        }
        else
        {
            _uiService.HideAllWindows();
            FinishRun();
        }
    }

    /// <summary>
    ///     Downloads and synchronizes mod files, showing progress UI
    /// </summary>
    private async Task SyncMods(SyncPathFileList filesToAdd, SyncPathFileList filesToUpdate,
        SyncPathFileList directoriesToCreate, SyncPathFileList filesToRemove)
    {
        _uiService.HideAllWindows();

        var effectiveRemovedFiles = filesToRemove;

        if (!_configService.IsHeadless())
        {
            _uiService.ShowProgressWindow();
        }

        Progress<(int current, int total)> progress = new(p => _uiService.UpdateProgress(p.current, p.total,
                Required.Count != 0 || NoRestart.Count != 0 ? null : () => Task.Run(CancelUpdatingMods)));

        Progress<(long current, long total)> byteProgress = new(p => _uiService.UpdateByteProgress(p.current, p.total));

        try
        {
            await _syncService.SyncModsAsync(
                filesToAdd,
                filesToUpdate,
                directoriesToCreate,
                effectiveRemovedFiles,
                _remoteModFiles,
                ProcessedSyncPaths,
                _configService.DeleteRemovedFiles.Value,
                PendingUpdatesDir,
                progress,
                byteProgress,
                _cts.Token
            );

            _uiService.HideProgressWindow();

            if (!_cts.IsCancellationRequested)
            {
                // The downloads are done and the removals are either carried out or staged, so what
                // the server offered is now what this install holds. A cancelled run deliberately
                // skips this and keeps the previous record.
                SaveInstalledRecord(filesToAdd.Values.Concat(filesToUpdate.Values)
                    .SelectMany(files => files)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase));

                if (NoRestartMode)
                {
                    // No restart-required files changed — updates were applied immediately.
                    ClearPendingUpdates();
                    FinishRun();
                }
                else
                {
                    // Record what still has to happen BEFORE handing control to the player. If they
                    // close the game instead of clicking restart, the next start replays this.
                    PendingUpdateManifest manifest = BuildPendingManifest(effectiveRemovedFiles);
                    WritePendingManifest(manifest);

                    if (!_configService.IsHeadless())
                        _uiService.ShowRestartWindow(() =>
                        {
                            ApplyPendingUpdates(manifest);
                            RequestQuit();
                        });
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
                _uiService.ShowErrorWindow(RequestQuit);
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

        // Cancelled by the player, so there is nothing to resume later.
        ClearPendingUpdates();

        FinishRun();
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
        ApplyPendingUpdates(BuildPendingManifest(effectiveRemovedFiles));
        RequestQuit();
    }

    /// <summary>
    ///     Flatten the restart-required directory creations and deletions into a manifest, applying
    ///     the RestartRequired / DeleteRemovedFiles / Enforced rules once, here. The result needs no
    ///     server data, so it can be replayed at startup by a later session.
    /// </summary>
    private PendingUpdateManifest BuildPendingManifest(SyncPathFileList effectiveRemovedFiles)
    {
        List<string> directories = ProcessedSyncPaths
            .Where(sp => sp.RestartRequired)
            .SelectMany(sp => _createdDirectories.TryGetValue(sp.Path, out List<string>? dirs) ? dirs : [])
            .ToList();

        List<string> removals = ProcessedSyncPaths
            .Where(sp => sp.RestartRequired && (_configService.DeleteRemovedFiles.Value || sp.Enforced))
            .SelectMany(sp => effectiveRemovedFiles.TryGetValue(sp.Path, out List<string>? files) ? files : [])
            .ToList();

        return new PendingUpdateManifest
        {
            DirectoriesToCreate = directories,
            FilesToRemove = removals,
            Exclusions = _remoteExclusions
        };
    }

    /// <summary>
    ///     Persist the manifest for a staged update. Called as soon as the download completes, not
    ///     when the player clicks restart — the whole point is that it outlives this session.
    /// </summary>
    private static void WritePendingManifest(PendingUpdateManifest manifest)
    {
        try
        {
            File.WriteAllText(PendingManifestPath, Json.Serialize(manifest));
        }
        catch (Exception ex)
        {
            Logger.LogError($"Failed to record pending update manifest: {ex.Message}. " +
                            "Staged files will still be applied, but queued deletions may be lost.");
        }
    }

    /// <summary>
    ///     Read the manifest for a previously staged update. A missing or unreadable manifest is not
    ///     fatal: the staged files are still applied, we just cannot replay deletions.
    /// </summary>
    private static PendingUpdateManifest ReadPendingManifest()
    {
        try
        {
            if (File.Exists(PendingManifestPath))
            {
                return Json.Deserialize<PendingUpdateManifest>(File.ReadAllText(PendingManifestPath));
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning($"Could not read pending update manifest: {ex.Message}. " +
                              "Staged files will be applied without replaying queued deletions.");
        }

        return new PendingUpdateManifest();
    }

    /// <summary>
    ///     Compile the exclusions a staged update recorded. One that will not compile is dropped with
    ///     a warning: the rest of the update still has to land.
    /// </summary>
    private static List<Regex> CompileStagedExclusions(PendingUpdateManifest manifest)
    {
        List<Regex> compiled = [];

        foreach (string pattern in manifest.Exclusions)
        {
            try
            {
                compiled.Add(Glob.CreateNoEnd(pattern));
            }
            catch (Exception ex)
            {
                Logger.LogWarning($"Ignoring the staged exclusion '{pattern}': {ex.Message}");
            }
        }

        return compiled;
    }

    /// <summary>
    ///     Apply a staged restart-required update: copy the staged mirror over the game root, create
    ///     queued directories and remove queued files, using the rename-then-copy fallback for files
    ///     the running process still has mapped. Clears the staging area only once that succeeds.
    /// </summary>
    private void ApplyPendingUpdates(PendingUpdateManifest manifest)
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

                    // Walked out of the staging area, so it cannot hold '..' — unless a link put it
                    // there. Checked anyway: this loop writes over the game folder, and the check
                    // costs nothing next to the copy it guards.
                    if (!InstallPath.TryResolve(gameRoot, relativePath, out string dst))
                    {
                        Logger.LogError(InstallPath.RefusalMessage(relativePath, gameRoot));
                        continue;
                    }

                    string? dstDir = Path.GetDirectoryName(dst);
                    if (!string.IsNullOrEmpty(dstDir) && !Directory.Exists(dstDir))
                        Directory.CreateDirectory(dstDir);
                    try
                    {
                        File.Copy(src, dst, true);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        string backup = dst + NarcoNetOldExtension;
                        if (File.Exists(backup)) File.Delete(backup);
                        File.Move(dst, backup);
                        File.Copy(src, dst);
                        Logger.LogInfo($"Replaced locked file via rename: {relativePath}");
                    }
                    Logger.LogInfo($"Copied: {relativePath}");
                }
            }

            foreach (string dir in manifest.DirectoriesToCreate)
            {
                try
                {
                    if (!InstallPath.TryResolve(gameRoot, dir, out string fullDir))
                    {
                        Logger.LogError(InstallPath.RefusalMessage(dir, gameRoot));
                        continue;
                    }

                    Directory.CreateDirectory(fullDir);
                    Logger.LogInfo($"Created directory: {dir}");
                }
                catch (Exception ex)
                {
                    Logger.LogError($"Failed to create directory '{dir}': {ex.Message}");
                }
            }

            List<Regex> stagedExclusions = CompileStagedExclusions(manifest);

            foreach (string file in manifest.FilesToRemove)
            {
                try
                {
                    switch (Sync.RemoveLocalEntry(gameRoot, file, stagedExclusions))
                    {
                        case Sync.RemovalOutcome.Deleted:
                            Logger.LogInfo($"Deleted: {file}");
                            break;

                        case Sync.RemovalOutcome.Excluded:
                            Logger.LogInfo($"Left '{file}' alone: it is excluded.");
                            break;

                        case Sync.RemovalOutcome.NotEmpty:
                            Logger.LogInfo(
                                $"Left '{file}' alone: it was empty when this update was staged and something has " +
                                "written to it since.");
                            break;

                        case Sync.RemovalOutcome.Unsafe:
                            Logger.LogError(InstallPath.RefusalMessage(file, gameRoot));
                            break;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                           && File.Exists(Path.Combine(gameRoot, file)))
                {
                    // Still mapped by this process. Rename it out of the way; the next start sweeps it.
                    string fullPath = Path.Combine(gameRoot, file);
                    string backup = fullPath + NarcoNetOldExtension;
                    if (File.Exists(backup)) File.Delete(backup);
                    File.Move(fullPath, backup);
                    Logger.LogInfo($"Renamed locked file for deletion: {file}");
                }
                catch (Exception ex)
                {
                    Logger.LogError($"Failed to delete '{file}': {ex.Message}");
                }
            }

            // Only now that everything landed is it safe to drop the staging area. Clearing it
            // earlier is what used to lose accepted updates.
            ClearPendingUpdates();

            Logger.LogInfo("Restart-required updates applied successfully. Exiting for restart.");
        }
        catch (Exception ex)
        {
            Logger.LogError($"Failed to apply pending updates in-process: {ex.Message}");
            Logger.LogError($"Stack trace: {ex.StackTrace}");
            Logger.LogError("The staged update has been kept and will be retried on the next start.");
        }
    }

    /// <summary>
    ///     Discard the staging area and its manifest, after the update has been applied or cancelled.
    /// </summary>
    private static void ClearPendingUpdates()
    {
        if (Directory.Exists(PendingUpdatesDir))
            Directory.Delete(PendingUpdatesDir, true);

        if (File.Exists(PendingManifestPath))
            File.Delete(PendingManifestPath);
    }

    /// <summary>
    ///     Apply an update that was staged by a previous session but never applied — the player
    ///     closed the game instead of clicking "restart", or it crashed. Previously this directory
    ///     was deleted at startup, silently throwing away an update the player had already accepted
    ///     and downloaded, leaving the client permanently out of sync.
    /// </summary>
    /// <returns>True if an update was applied and the game must now restart.</returns>
    private bool ResumePendingUpdates()
    {
        if (!Directory.Exists(PendingUpdatesDir))
        {
            // A manifest with no staged files is leftover state; drop it.
            if (File.Exists(PendingManifestPath)) File.Delete(PendingManifestPath);
            return false;
        }

        PendingUpdateManifest manifest = ReadPendingManifest();
        int stagedFiles = Directory.EnumerateFiles(PendingUpdatesDir, "*", SearchOption.AllDirectories).Count();

        if (stagedFiles == 0 && manifest.IsEmpty)
        {
            ClearPendingUpdates();
            return false;
        }

        Logger.LogWarning(
            $"Found an update from a previous session that was accepted but never applied " +
            $"({stagedFiles} file(s) staged, {manifest.FilesToRemove.Count} queued for removal). " +
            "Applying it now — the game will need to restart.");

        ApplyPendingUpdates(manifest);

        // The staging area is only cleared on success, so its absence means the apply worked.
        return !Directory.Exists(PendingUpdatesDir);
    }

    /// <summary>
    ///     Stop a raid host from syncing when the server did not apply its profile.
    ///
    ///     Only a headless is at risk: a player client falling back to the base configuration gets
    ///     the mods it wanted anyway. Defining the profile is the only way forward — what goes in it
    ///     is the admin's business, but there has to be one.
    /// </summary>
    /// <returns>True when this client must not sync.</returns>
    private bool RefuseUnprofiledHeadless()
    {
        bool isRaidHost = _configService.IsHeadless() ||
                          string.Equals(_profile.Name, ClientConfigService.HeadlessProfileName,
                              StringComparison.OrdinalIgnoreCase);

        if (!isRaidHost || _profile.Name.Length == 0 ||
            string.Equals(_server.AppliedProfile, _profile.Name, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        Logger.LogError(
            $"NarcoNet: this client asked to sync as profile '{_profile.Name}', but the server did not apply it. " +
            "That profile is what keeps client-only mods off a raid host, so syncing without it would deliver " +
            "every mod a player gets — including ones that stop a headless hosting raids. Nothing has been synced. " +
            $"Add a '{ClientConfigService.HeadlessProfileName}' profile to the server's config.yaml — a config " +
            "generated by this version ships one you can copy.");

        ReportFailure(
            $"{_metadata.Name} did not sync: the server did not apply the '{_profile.Name}' profile, " +
            "which is what keeps client-only mods off a raid host. See BepInEx/LogOutput.log.");

        return true;
    }

    /// <summary>
    ///     One line describing how this client identified itself and whether the server agreed.
    ///     The mismatch case is the interesting one: a container whose NARCONET_PROFILE is misspelled
    ///     syncs as an ordinary client, which is otherwise silent and looks like nothing happened.
    /// </summary>
    private string DescribeProfile()
    {
        // The server puts a player in a group by who they are, so it is never the name asked for.
        if (_server is { PlayerKnown: true, AppliedProfile.Length: > 0 }
            && !string.Equals(_server.AppliedProfile, _profile.Name, StringComparison.OrdinalIgnoreCase))
        {
            return $"Group '{_server.AppliedProfile}'";
        }

        if (_profile.Name.Length == 0)
        {
            return "Standard client (no profile)";
        }

        if (string.Equals(_server.AppliedProfile, _profile.Name, StringComparison.OrdinalIgnoreCase))
        {
            return $"Profile '{_profile.Name}'";
        }

        // Only a player client reaches here: an inferred name means a raid host, which stopped at
        // RefuseUnprofiledHeadless rather than syncing without its profile. So this is someone who
        // typed a name the server did not apply, and losing it costs them nothing but the surprise.
        Logger.LogWarning(
            $"NarcoNet: this client asked to sync as profile '{_profile.Name}', but the server did not apply it. " +
            "Either the profile is not defined in the server config, or the server predates profile support. " +
            "Syncing as a standard client.");

        return $"Profile '{_profile.Name}' NOT applied by server — syncing as standard client";
    }

    /// <summary>
    ///     Removes the scratch files a previous run left inside the sync paths.
    ///
    ///     <c>.narconet_old</c> is a DLL that was memory-mapped when we updated it — we renamed it
    ///     out of the way and copied the new version. Now that the process restarted, it is no
    ///     longer mapped and can go. <c>.narconet_part</c> is a download that never finished; the
    ///     one that did was renamed over its destination, so anything still carrying the suffix
    ///     belongs to a run that was killed.
    /// </summary>
    /// <param name="roots">
    ///     Gameroot-relative directories to sweep. Both kinds only ever appear inside sync paths, so
    ///     scanning the whole install was both unnecessary and slow: a full recursive walk of a 40+ GB
    ///     game folder ran on the main thread before the first yield, stalling startup for seconds.
    /// </param>
    private static void CleanupTransientFiles(IEnumerable<string> roots)
    {
        string gameRoot = Directory.GetCurrentDirectory();
        string[] suffixes = [NarcoNetConstants.OldExtension, NarcoNetConstants.PartExtension];

        foreach (string root in roots)
        {
            if (!InstallPath.TryResolve(gameRoot, root, out string fullRoot))
            {
                Logger.LogError(InstallPath.RefusalMessage(root, gameRoot));
                continue;
            }

            try
            {
                // A sync path may target a single file; its scratch files land beside it.
                string searchDir = Directory.Exists(fullRoot) ? fullRoot : Path.GetDirectoryName(fullRoot) ?? string.Empty;
                if (string.IsNullOrEmpty(searchDir) || !Directory.Exists(searchDir))
                {
                    continue;
                }

                foreach (string suffix in suffixes)
                {
                    foreach (string file in Directory.EnumerateFiles(searchDir, "*" + suffix, SearchOption.AllDirectories))
                    {
                        try
                        {
                            File.Delete(file);
                            Logger.LogDebug($"Cleaned up leftover file: {file}");
                        }
                        catch (Exception ex)
                        {
                            Logger.LogWarning($"Could not delete {file}: {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.LogWarning($"Error during leftover file cleanup under '{root}': {ex.Message}");
            }
        }
    }

    /// <summary>
    ///     Main plugin initialization coroutine - fetches server config and checks for updates
    /// </summary>
    private IEnumerator StartPlugin()
    {
        _cts = new CancellationTokenSource();

        // Resume — never discard — an update a previous session downloaded but never applied.
        bool resumed;
        try
        {
            resumed = ResumePendingUpdates();
        }
        catch (Exception ex)
        {
            Logger.LogError($"Failed to resume pending updates: {ex.Message}. Staged files are kept for the next start.");
            resumed = false;
        }

        if (resumed)
        {
            if (_configService.IsHeadless())
            {
                Logger.LogWarning("Pending update applied — restarting.");
                RequestQuit();
                yield break;
            }

            _uiService.ShowRestartWindow(RequestQuit);
            _pluginFinished = true;
            yield break;
        }

        // Stated up front and unconditionally: when a container syncs the wrong file set, the first
        // question is always which profile it actually claimed to be.
        Logger.LogInfo(_profile.Name.Length == 0
            ? "NarcoNet: asking for no profile; the server decides whether this player is in a group."
            : $"NarcoNet: syncing as profile '{_profile.Name}'.");

        Logger.LogDebug("Requesting server version...");
        Task<string> versionTask = _server.GetNarcoNetVersion();
        while (!versionTask.IsCompleted)
        {
            yield return null;
        }

        try
        {
            string? version = versionTask.Result;

            Logger.LogInfo($"NarcoNet plugin loaded");
            Logger.LogDebug($"Server version: {version}");

            string own = _metadata.Version.ToString();

            // Below the server's minimum, it serves this plugin's own folder and nothing else, so
            // this run installs the update and asks for a restart. Said plainly here because
            // otherwise it looks like the server lost every mod it had.
            if (ClientCompatibility.IsTooOld(own))
            {
                Logger.LogWarning(
                    $"NarcoNet {own} is older than the {NarcoNetConstants.MinimumCompatibleClient} the server "
                    + "expects. This start updates NarcoNet itself and nothing else; mods sync on the next one.");
            }
            else if (version != own)
            {
                Logger.LogWarning(
                    $"Version mismatch: Server is running {version}, client is running {own}");
            }
        }
        catch (Exception e)
        {
            Logger.LogError(e);
            ReportFailure(
                $"Could not load {_metadata.Name} due to error requesting server version. Please ensure the server mod is properly installed and try again."
            );
            yield break;
        }

        Logger.LogDebug("Requesting sync paths...");
        Task<List<SyncPath>> syncPathTask = _server.GetLocalSyncPaths();
        while (!syncPathTask.IsCompleted)
        {
            yield return null;
        }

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
            ReportFailure(
                $"Could not load {_metadata.Name} due to error requesting sync paths: {e.Message}"
            );
            yield break;
        }

        Logger.LogDebug("Validating sync paths...");
        string? validationError = _initService.ValidateSyncPaths(syncPaths, Directory.GetCurrentDirectory());
        if (validationError != null)
        {
            ReportFailure(
                $"Could not load {_metadata.Name} due to invalid sync path. {validationError}"
            );
            yield break;
        }

        Logger.LogDebug("Loading configuration...");
        try
        {
            _configService.Initialize(Config, syncPaths);
            _syncService.AllowFullPathWipes = _configService.AllowFullPathWipes.Value;

            // Now that the sync paths are known, drop any .narconet_old files left by a previous
            // rename-then-copy update. Must happen before local hashing so they are never compared.
            CleanupTransientFiles(syncPaths.Select(sp => sp.Path));
        }
        catch (Exception e)
        {
            Logger.LogError($"Failed to bind sync path configuration:\n{e}");
            ReportFailure(
                $"Could not load {_metadata.Name} due to error binding sync path configs. Please check your server configuration and try again."
            );
        }

        // A raid host whose profile the server did not apply would be served the same files as a
        // player: every client-side mod, some of which stop it hosting raids. NarcoNet cannot know
        // which, so it stops instead of guessing. Syncing nothing leaves the machine as it was —
        // out of date and obviously so, rather than quietly broken mid-raid.
        if (RefuseUnprofiledHeadless())
        {
            yield break;
        }

        Logger.LogDebug("Loading local exclusions...");
        try
        {
            _localExclusions = _initService.LoadLocalExclusions(
                LocalExclusionsPath,
                _configService.GetRetiredHeadlessTemplate()
            );
        }
        catch (Exception e)
        {
            Logger.LogError(e);
            ReportFailure(
                $"Could not load {_metadata.Name} due to error with local exclusions. Please check BepInEx/LogOutput.log for more information."
            );
            yield break;
        }

        Logger.LogDebug("Requesting exclusions from server...");

        List<string>? exclusions;
        Task<List<string>> exclusionsTask = _server.GetListExclusions();
        while (!exclusionsTask.IsCompleted)
        {
            yield return null;
        }

        try
        {
            exclusions = exclusionsTask.Result;
        }
        catch (Exception e)
        {
            Logger.LogError(e);
            ReportFailure(
                $"Could not load {_metadata.Name} due to error requesting exclusions. Please ensure the server mod is properly installed and try again."
            );
            yield break;
        }

        Task<SettingRules?> settingsTask = _server.GetSettings();
        while (!settingsTask.IsCompleted)
        {
            yield return null;
        }

        TakeSettings(settingsTask);

        // A raid host has no game UI and is shown no windows, so waiting for one only ever ended in
        // the timeout below — which stops the plugin, and a headless that stops never syncs.
        if (_configService.IsHeadless())
        {
            Logger.LogDebug("Headless client, not waiting for the game UI.");
        }
        else
        {
            Logger.LogDebug("Waiting for UI to initialize...");

            // Bounded: if another plugin fails during startup the game UI may never come up, and an
            // unbounded wait here left NarcoNet hanging silently forever — which users report
            // as "the game froze", with nothing in the log to explain it.
            float uiDeadline = Time.realtimeSinceStartup + GameUiWaitTimeoutSeconds;
            while (!Singleton<CommonUI>.Instantiated && Time.realtimeSinceStartup <= uiDeadline)
            {
                yield return null;
            }

            if (!Singleton<CommonUI>.Instantiated)
            {
                Logger.LogError(
                    $"The game UI did not initialise within {GameUiWaitTimeoutSeconds:F0} seconds, so NarcoNet " +
                    "cannot show its sync windows and is stopping. This is normally caused by another plugin " +
                    "failing during startup — check the entries above this one in the log.");
                ReportFailure(
                    $"{_metadata.Name} stopped because the game UI never initialised — another plugin most likely failed to load.");
                _pluginFinished = true;
                yield break;
            }
        }

        Logger.LogDebug("Hashing local files...");
        if (exclusions == null)
        {
            yield break;
        }

        if (!_configService.IsHeadless())
        {
            _uiService.ShowDiagnosticWindow();
        }

        // Shown before anything else, because "which profile am I syncing as" is the first question
        // when a client ends up with the wrong file set.
        _uiService.UpdateDiagnosticStep("profile", DescribeProfile(), DiagnosticState.Done);

        _uiService.UpdateDiagnosticStep("local_hash", "Hashing local files...", DiagnosticState.InProgress);

        {
            exclusions = LoadDelivered(exclusions);
            _remoteExclusions = exclusions;

            // NarcoNet's own folder is off-limits to syncing, whatever the server says.
            //
            // It holds this install's state, not content: the record of what NarcoNet installed,
            // updates staged for the next restart, the player's own exclusion list. None of it
            // exists on the server, so a sync path covering the folder — and nothing stops an admin
            // adding one — makes every file in it a local file the server does not have, which is
            // the definition of a removal.
            //
            // On the server's list rather than the local one, because local exclusions do not apply
            // to an enforced path and this has to hold everywhere.
            // ...and this plugin's own settings file, which lives among the mod configs an admin may
            // legitimately want to sync. It holds the player's F12 choices, and those decide what is
            // installed — letting the server replace it would install mods they declined.
            // ...and SPT's own plugins, which a server without a game install does not have.
            List<Regex> remoteExclusionRegex = WithOwnFiles(exclusions);
            List<Regex> localExclusionRegex = _localExclusions.Select(Glob.CreateNoEnd).ToList();

            // Re-checked when removals are carried out, which can be a session after this comparison.
            _syncService.Exclusions = remoteExclusionRegex;

            _installed = InstalledFiles.Load(InstalledFilesPath, Logger.LogWarning);
            _uninstalling = ResolveUninstalling(syncPaths);

            if (_uninstalling.Count > 0)
            {
                Logger.LogInfo(
                    $"NarcoNet: uninstalling {_uninstalling.Count} sync path(s): "
                    + string.Join(", ", _uninstalling.Select(sp => sp.Path)));
            }

            // The comparison spans both: paths kept in step, and paths on the way out.
            List<SyncPath> processedSyncPaths = [.. EnabledSyncPaths, .. _uninstalling];

            Task<SyncPathModFiles> localModFilesTask = Sync.HashLocalFiles(
                Directory.GetCurrentDirectory(),
                processedSyncPaths,
                remoteExclusionRegex,
                localExclusionRegex
            );

            while (!localModFilesTask.IsCompleted)
            {
                yield return null;
            }

            if (localModFilesTask.IsFaulted)
            {
                Logger.LogError($"Failed to hash local files: {localModFilesTask.Exception?.GetType().Name}: {localModFilesTask.Exception?.Message}");
                if (localModFilesTask.Exception?.InnerException != null)
                {
                    Logger.LogError($"Inner exception: {localModFilesTask.Exception.InnerException.GetType().Name}: {localModFilesTask.Exception.InnerException.Message}");
                }
                Logger.LogError($"Stack trace: {localModFilesTask.Exception?.StackTrace}");
                _uiService.UpdateDiagnosticStep("local_hash", "Error hashing local files", DiagnosticState.Error);
                ReportFailure(
                    $"Could not load {_metadata.Name} due to error hashing local files: {localModFilesTask.Exception?.InnerException?.Message ?? localModFilesTask.Exception?.Message}"
                );
                _pluginFinished = true;
                yield break;
            }

            _localModFiles = localModFilesTask.Result;
            SyncPathModFiles localModFiles = _localModFiles;
            int localFileCount = localModFiles.Sum(kvp => kvp.Value.Count);

            Logger.LogDebug($"Hashed {localFileCount} local files");
            _uiService.UpdateDiagnosticStep("local_hash", $"Done — {localFileCount} files hashed", DiagnosticState.Done);

            File.WriteAllText(LocalHashesPath, Json.Serialize(localModFiles));

            Logger.LogDebug("Requesting remote hashes...");
            _uiService.UpdateDiagnosticStep("remote_hash", "Fetching remote hashes...", DiagnosticState.InProgress);
            Task<SyncPathModFiles> remoteHashesTask =
                _server.GetRemoteHashes(EnabledSyncPaths);
            while (!remoteHashesTask.IsCompleted)
            {
                yield return null;
            }

            // Asked again, because the server's rules can change while the game loads: a file that got
            // its first one since the first answer is missing from the listing, and would look like one
            // the server dropped. Both answers count, whichever way the rules changed.
            Task<List<string>> laterExclusionsTask = _server.GetListExclusions();
            while (!laterExclusionsTask.IsCompleted)
            {
                yield return null;
            }

            if (!laterExclusionsTask.IsCompletedSuccessfully)
            {
                Logger.LogError($"Failed to request exclusions again: {laterExclusionsTask.Exception?.InnerException?.Message}");
                _uiService.UpdateDiagnosticStep("remote_hash", "Error fetching remote hashes", DiagnosticState.Error);
                ReportFailure(
                    $"Could not load {_metadata.Name} due to error requesting exclusions. Please ensure the server mod is properly installed and try again."
                );
                _pluginFinished = true;
                yield break;
            }

            exclusions = [.. exclusions.Union(LoadDelivered(laterExclusionsTask.Result))];
            _remoteExclusions = exclusions;
            remoteExclusionRegex = WithOwnFiles(exclusions);
            _syncService.Exclusions = remoteExclusionRegex;
            ListingRules.LeaveOut(_localModFiles, remoteExclusionRegex);

            try
            {
                SyncPathModFiles? remoteHashes = remoteHashesTask.Result;
                if (remoteHashes == null)
                {
                    Logger.LogError("Remote hashes task returned null");
                    yield break;
                }

                _remoteModFiles = remoteHashes;

                // Before the empty listings below, which are not the server's answer, and before the
                // exclusions: a file the player excluded is still one the server offers them.
                ApplyListingRules(
                [
                    .. syncPaths.Select(sp => sp.Path)
                        .Except(EnabledSyncPaths.Select(sp => sp.Path), StringComparer.OrdinalIgnoreCase),
                ]);

                // A path being uninstalled was never requested, so the server said nothing about
                // it. An explicit empty listing is what the comparison expects; a missing key is
                // what it throws on.
                foreach (SyncPath syncPath in _uninstalling)
                {
                    if (!_remoteModFiles.ContainsKey(syncPath.Path))
                    {
                        _remoteModFiles[syncPath.Path] = new Dictionary<string, ModFile>(StringComparer.OrdinalIgnoreCase);
                    }
                }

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
                ReportFailure(
                    $"Could not load {_metadata.Name} due to error requesting server mod list: {errorMsg}"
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
                ReportFailure(
                    $"Could not load {_metadata.Name} due to error analyzing mod files: {e.Message}"
                );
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

                if (syncPath.Enforced) continue;
                {
                    Regex? matchedLocal = localExclusions.FirstOrDefault(r => r.IsMatch(normalized));
                    if (matchedLocal == null) continue;
                    keysToRemove.Add(filePath);
                    filteredLog.AppendLine($"LOCAL_EXCL  | {filePath} | pattern: {matchedLocal}");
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

    /// <summary>
    ///     Disposes resources
    /// </summary>
    public override bool Unload()
    {
        _cts.Dispose();
        return true;
    }
}
