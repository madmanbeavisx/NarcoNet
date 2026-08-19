using BepInEx.Configuration;
using NarcoNet.Utilities;

namespace NarcoNet.Services;

/// <summary>
///     Service interface for managing client configuration
/// </summary>
public interface IClientConfigService
{
    /// <summary>
    ///     Which profile this client should identify as, sent to the server on every request.
    ///     Empty means "no profile", which is how a plain player client behaves.
    /// </summary>
    ProfileSelection ResolveProfile();

    /// <summary>
    ///     Gets the configuration entry for deleting removed files
    /// </summary>
    ConfigEntry<bool> DeleteRemovedFiles { get; }

    /// <summary>
    ///     Gets the configuration entry allowing a sync path to be wiped entirely when the server
    ///     advertises no files for it. Off by default — see ClientSyncService.AllowFullPathWipes.
    /// </summary>
    ConfigEntry<bool> AllowFullPathWipes { get; }

    /// <summary>
    ///     Gets the configuration entry for auto-closing the diagnostic window after sync
    /// </summary>
    ConfigEntry<bool> AutoCloseDiagnostic { get; }

    /// <summary>
    ///     Gets the sync path toggle configurations
    /// </summary>
    Dictionary<string, ConfigEntry<bool>> SyncPathToggles { get; }

    /// <summary>
    ///     Gets the list of enabled sync paths based on configuration
    /// </summary>
    List<SyncPath> EnabledSyncPaths { get; }

    /// <summary>
    ///     Initializes configuration from server sync paths
    /// </summary>
    void Initialize(ConfigFile config, List<SyncPath> syncPaths);

    /// <summary>
    ///     Checks if the client is running in headless mode
    /// </summary>
    bool IsHeadless();

    /// <summary>
    ///     The headless exclusion list this plugin used to write to Exclusions.json for itself.
    ///     Kept only so a file still holding it can be recognised and cleared — see
    ///     <see cref="IClientInitializationService.LoadLocalExclusions"/>.
    /// </summary>
    List<string> GetRetiredHeadlessTemplate();
}
