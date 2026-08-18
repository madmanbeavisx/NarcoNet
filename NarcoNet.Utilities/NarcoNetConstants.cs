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
