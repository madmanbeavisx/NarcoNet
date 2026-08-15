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

    // Plugin GUIDs
    public const string PluginGuid = "com.madmanbeavis.narconet";
    public const string ClientPluginGuid = PluginGuid + ".client";
    public const string ServerPluginGuid = PluginGuid + ".server";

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
