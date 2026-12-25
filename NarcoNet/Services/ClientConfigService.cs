using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using NarcoNet.Utilities;

namespace NarcoNet.Services;

/// <summary>
///     Manages client configuration settings
/// </summary>
public class ClientConfigService : IClientConfigService
{
    /// <summary>
    ///     The headless exclusion list this plugin used to write to Exclusions.json on a headless's
    ///     first run, back when the client had to guess what a raid host should not receive. The
    ///     server's 'headless' profile owns that now, and a headless whose profile the server does
    ///     not apply refuses to sync rather than guessing.
    ///
    ///     Nothing writes this any more. It is kept, frozen, so an Exclusions.json still holding it
    ///     can be recognised and cleared — do not add to it or regenerate it from the server
    ///     template, or files written by 1.3.0 and earlier stop being recognised and keep excluding
    ///     mods forever. Delete once those installs are gone.
    /// </summary>
    private static readonly List<string> RetiredHeadlessTemplate =
    [
        "BepInEx/plugins/Fika/Fika.Headless*",
        "BepInEx/plugins/Fika/LICENSE-HEADLESS*",
        "BepInEx/plugins/AirFilterQOLClientMod.dll",
        "BepInEx/plugins/AllQuestsCheckmarks/",
        "BepInEx/plugins/AmandsSense/",
        "BepInEx/plugins/BorkelRNVG/",
        "BepInEx/plugins/BringBackConcussion.dll",
        "BepInEx/plugins/CaliberUnderName.dll",
        "BepInEx/plugins/CloudSix/",
        "BepInEx/plugins/com.swiftxp.spt.showmethemoney/",
        "BepInEx/plugins/com.swiftxp.spt.showmethemoney.quicksell/",
        "BepInEx/plugins/ContinuousHealing.dll",
        "BepInEx/plugins/Deminvincibility.dll",
        "BepInEx/plugins/DrakiaXYZ-GildedKeyStorage-Client.dll",
        "BepInEx/plugins/mpstark-dynamicmaps",
        "BepInEx/plugins/flir.*",
        "BepInEx/plugins/dvize.GTFO",
        "BepInEx/plugins/flir.IncreaseLookDirection/",
        "BepInEx/plugins/FOVFix.dll",
        "BepInEx/plugins/Gaylatea-UseLooseLoot.dll",
        "BepInEx/plugins/HallOfFameImprovements.dll",
        "BepInEx/plugins/HandsAreNotBusy.dll",
        "BepInEx/plugins/headshotdarkness/",
        "BepInEx/plugins/HealingAutoCancel.dll",
        "BepInEx/plugins/HollywoodFX/",
        "BepInEx/plugins/HollywoodGraphics/",
        "BepInEx/plugins/MedEffectsHUD/",
        "BepInEx/plugins/MoxoPixel.MenuOverhaul/",
        "BepInEx/plugins/SkillDistribution-Client.dll",
        "BepInEx/plugins/SPTPropaneRemover.dll",
        "BepInEx/plugins/Tetris.DeHazardifier.dll",
        "BepInEx/plugins/Tosox.ChamberAmmoInfo.dll",
        "BepInEx/plugins/Tosox.DynamicItemWeights/",
        "BepInEx/plugins/Tosox.DynamicItemWeights.dll",
        "BepInEx/plugins/Tyfon.HideoutInProgress.dll",
        "BepInEx/plugins/VisualAssist/",
        "BepInEx/plugins/DrakiaXYZ-QuestTracker",
        "BepInEx/plugins/IcyClawz.MunitionsExpert.dll",
        "BepInEx/plugins/Kaeno-TraderScrolling.dll",
        "BepInEx/Plugins/NerfBotGrenades.dll",
        "BepInEx/plugins/Terkoiz.Skipper.dll",
        "BepInEx/plugins/ChouUn.Iof.dll",
        "BepInEx/plugins/acidphantasm-stattrack/",
        "BepInEx/plugins/InteractableExfilsAPI/"
    ];

    private ConfigEntry<bool>? _deleteRemovedFiles;
    private ConfigEntry<bool>? _allowFullPathWipes;
    private ConfigEntry<bool>? _autoCloseDiagnostic;
    private Dictionary<string, ConfigEntry<bool>>? _syncPathToggles;
    private List<SyncPath>? _syncPaths;

    /// <inheritdoc/>
    public ConfigEntry<bool> DeleteRemovedFiles =>
        _deleteRemovedFiles ?? throw new InvalidOperationException("Configuration not initialized");

    /// <inheritdoc/>
    public ConfigEntry<bool> AllowFullPathWipes =>
        _allowFullPathWipes ?? throw new InvalidOperationException("Configuration not initialized");

    /// <inheritdoc/>
    public ConfigEntry<bool> AutoCloseDiagnostic =>
        _autoCloseDiagnostic ?? throw new InvalidOperationException("Configuration not initialized");

    /// <inheritdoc/>
    public Dictionary<string, ConfigEntry<bool>> SyncPathToggles =>
        _syncPathToggles ?? throw new InvalidOperationException("Configuration not initialized");

    /// <inheritdoc/>
    public List<SyncPath> EnabledSyncPaths
    {
        get
        {
            if (_syncPaths == null)
            {
                throw new InvalidOperationException("Configuration not initialized");
            }

            if (_syncPathToggles == null)
            {
                return [];
            }

            return _syncPaths
                .Where(syncPath => ToggleBinding.IsSynced(syncPath, _syncPathToggles[syncPath.Path].Value))
                .ToList();
        }
    }

    /// <inheritdoc/>
    public void Initialize(ConfigFile config, List<SyncPath> syncPaths)
    {
        var deleteRemovedFiles = config.Bind(
            "General",
            "Delete Removed Files",
            true,
            "Should the mod delete files that have been removed from the server?"
        );

        var allowFullPathWipes = config.Bind(
            "General",
            "Allow Full Path Wipes",
            false,
            "Allow the server to delete EVERY file under a sync path when it advertises no files "
            + "there at all. This normally means the path is missing or misconfigured on the server, "
            + "so NarcoNet refuses it by default. Only enable if you know such a deletion is intended."
        );

        var autoCloseDiagnostic = config.Bind(
            "General",
            "Auto-Close Diagnostic Window",
            true,
            "Automatically close the sync diagnostic window when sync completes. Disable for debugging."
        );

        // Before anything under this section is bound: a saved choice is still just a line in the
        // file at this point, and binding is what turns it into one we can no longer tell apart
        // from a default.
        Dictionary<string, bool> carried =
            ToggleBinding.CarryOver(config, syncPaths, NarcoPlugin.Logger.LogInfo);

        string gameRoot = Directory.GetCurrentDirectory();

        var syncPathToggles = syncPaths
            .Select(syncPath => new KeyValuePair<string, ConfigEntry<bool>>(
                syncPath.Path,
                ToggleBinding.Bind(config, syncPath, carried, ToggleBinding.InstalledLocally(gameRoot, syncPath))))
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);

        // Assign all fields only after everything succeeds
        _syncPaths = syncPaths;
        _deleteRemovedFiles = deleteRemovedFiles;
        _allowFullPathWipes = allowFullPathWipes;
        _autoCloseDiagnostic = autoCloseDiagnostic;
        _syncPathToggles = syncPathToggles;
    }

    /// <inheritdoc/>
    public bool IsHeadless()
    {
        return IL2CPPChainloader.Instance?.Plugins.ContainsKey("com.fika.headless") ?? false;
    }

    /// <summary>
    ///     Environment variable a container uses to declare which profile it is. Read from the
    ///     environment rather than a config file so a Docker deployment can set it the same way it
    ///     already sets SPT_BACKEND_IP, with nothing baked into the image.
    /// </summary>
    public const string ProfileEnvironmentVariable = "NARCONET_PROFILE";

    /// <summary>
    ///     Well-known profile name assumed for a Fika headless client when nothing else says
    ///     otherwise, so existing headless deployments get their profile with no admin action.
    /// </summary>
    public const string HeadlessProfileName = "headless";

    /// <inheritdoc/>
    public ProfileSelection ResolveProfile()
    {
        // Explicit beats inferred: an admin who names a profile means it, even on a headless.
        string? fromEnvironment = Environment.GetEnvironmentVariable(ProfileEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return new ProfileSelection(fromEnvironment!.Trim(), Explicit: true);
        }

        return IsHeadless()
            ? new ProfileSelection(HeadlessProfileName, Explicit: false)
            : new ProfileSelection(string.Empty, Explicit: false);
    }

    /// <inheritdoc/>
    public List<string> GetRetiredHeadlessTemplate()
    {
        return RetiredHeadlessTemplate;
    }
}
