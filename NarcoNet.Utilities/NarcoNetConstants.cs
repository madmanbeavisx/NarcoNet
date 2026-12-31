namespace NarcoNet.Utilities;

/// <summary>
///     Solution-wide constants for NarcoNet
/// </summary>
public static class NarcoNetConstants
{
    // Branding
    public const string ProductName = "NarcoNet";
    public const string Author = "MadManBeavis";
    public const string PluginDisplayName = "MadManBeavis's NarcoNet";
    public const string PluginDirectoryName = "MadManBeavis-NarcoNet";

    /// <summary>
    ///     Declared by both the client plugin and the server mod. The Forge checks that each DLL
    ///     carries the registered GUID and that the two agree, so they must not be suffixed apart.
    ///     They cannot collide: BepInEx enforces uniqueness only among BepInEx/plugins and the SPT
    ///     loader only among user/mods.
    /// </summary>
    public const string PluginGuid = "com.madmanbeavis.narconet";

    /// <summary>
    ///     What the client declared up to 1.2.1. BepInEx names the config file after the GUID, so this
    ///     is still the settings file on every existing install. Remove once nobody upgrades from
    ///     1.2.1 or earlier.
    /// </summary>
    public const string LegacyClientPluginGuid = PluginGuid + ".client";

    /// <summary>
    ///     The oldest client this server will hand its full configuration to.
    ///
    ///     Bumped only when what a client <em>does</em> with the response changes — not for every
    ///     release. The breaks so far:
    ///
    ///     1.2.0 introduced sync profiles. A client older than that cannot tell the server it is a
    ///     Fika headless, so it is served the player mod set and ends up unable to host raids.
    ///
    ///     1.5.0 introduced opt-in sync paths. Before it, a client took every path the server
    ///     advertised as one it should sync; now a path can be advertised precisely so that it is
    ///     <em>not</em> synced until asked for. An older client reads that as an ordinary path and
    ///     installs the mod the admin was offering rather than imposing — quietly, on everyone.
    ///
    ///     2.1.0 introduced groups and first-time files. An older client does not say who is playing,
    ///     and would overwrite a player's own settings with the first-time ones on every start.
    ///
    ///     2.2.0 introduced locked and starting settings. The server no longer sends a settings file
    ///     that has rules, and an older client would have neither the file nor the values.
    ///
    ///     Anything below is served NarcoNet's own plugin folder and nothing else, so its only
    ///     available move is to update itself and restart. See NarcoNetHttpListener.
    /// </summary>
    public const string MinimumCompatibleClient = "2.2.0";

    /// <summary>
    ///     Marks a file the client renamed because it could not be replaced in place — it was still
    ///     mapped by the running process. Swept on the next start, once it is not.
    /// </summary>
    public const string OldExtension = ".narconet_old";

    /// <summary>
    ///     Marks a download in progress. A download writes here and is renamed over the destination
    ///     only once it is complete, so an interrupted one leaves the installed file untouched
    ///     rather than truncated. Swept on the next start, since a killed process leaves it behind.
    /// </summary>
    public const string PartExtension = ".narconet_part";

    /// <summary>Gameroot-relative folder the client plugin installs into.</summary>
    public const string PluginPath = "BepInEx/plugins/" + PluginDirectoryName;

    /// <summary>
    ///     Gameroot-relative folder of the patcher, which writes the server's settings before the mods
    ///     load. Apart from the plugin, since BepInEx only looks for patchers there.
    /// </summary>
    public const string PatcherPath = "BepInEx/patchers/" + PluginDirectoryName;

    public const string PluginFile = PluginPath + "/NarcoNet.dll";
    public const string PatcherFile = PatcherPath + "/NarcoNet.Patcher.dll";

    /// <summary>Everything NarcoNet installs on a client. The two belong together and update together.</summary>
    public static readonly string[] OwnClientFolders = [PluginPath, PatcherPath];

    /// <summary>Gameroot-relative folder BepInEx keeps plugin settings in.</summary>
    public const string ClientConfigDirectory = "BepInEx/config";

    /// <summary>
    ///     This plugin's own settings files, which are per-install state and never sync.
    ///
    ///     BepInEx names a settings file after the plugin GUID, so ours sits among the mod configs an
    ///     admin may well want to distribute. It holds the player's F12 sync-path choices — and since
    ///     those decide what is installed, letting the server overwrite or delete it would silently
    ///     install mods a player declined and remove ones they asked for.
    ///
    ///     Both names: releases up to 1.2.1 declared the suffixed GUID, and those files are still on
    ///     disk.
    /// </summary>
    public static readonly string[] PluginSettingsFiles =
    [
        $"{ClientConfigDirectory}/{PluginGuid}.cfg",
        $"{ClientConfigDirectory}/{LegacyClientPluginGuid}.cfg",
    ];

    /// <summary>
    ///     What SPT itself installs under BepInEx. Never synced in either direction: a client that
    ///     deleted these because its server does not have them could not start SPT again. Mirrored by
    ///     SptClientFiles in NarcoNetGo/internal/gameroot.
    /// </summary>
    public static readonly string[] SptClientFiles =
    [
        "BepInEx/plugins/sptushonka",
        "BepInEx/patchers/sptushonka-prepatch.dll",
    ];

    /// <summary>
    ///     Fika's server settings, which hold the API key that controls the server. Never synced,
    ///     whatever the config says: nobody signs in to download a file, and a player has no use for it.
    /// </summary>
    public const string FikaServerSettings = "SPT_Runtime/user/mods/fika-server/assets/configs";

    // Directory Names
    public const string DataDirectoryName = "NarcoNet_Data";

    /// <summary>
    ///     Folder inside the server mod's own directory for files NarcoNet generates at runtime
    ///     (diagnostic dumps and the like). Kept separate from config.yaml so the mod folder stays
    ///     readable, and inside the mod folder because that is writable in every deployment —
    ///     the server's working directory is not, in a container that drops privileges.
    /// </summary>
    public const string ServerDataDirectoryName = "data";
    public const string PendingUpdatesDirectoryName = "PendingUpdates";

    // URLs
    public static class Urls
    {
        public const string Repository = "https://github.com/MadManBeavis/NarcoNet";
        public const string Issues = "https://github.com/MadManBeavis/NarcoNet/issues";
        public const string Documentation = "https://github.com/MadManBeavis/NarcoNet/wiki";
    }
}
