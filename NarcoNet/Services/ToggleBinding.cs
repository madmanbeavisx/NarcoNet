using BepInEx.Configuration;

using NarcoNet.Utilities;

namespace NarcoNet.Services;

/// <summary>
///     The F12 toggles, and bringing a player's saved choices across when the key one is stored
///     under changes.
///
///     Toggles used to be stored under a sync path's <em>name</em>, which is server config an admin
///     can edit whenever they like. Renaming an entry therefore reset that toggle for every player
///     and left the old line behind as an orphan. They are keyed by <em>path</em> now — the identity
///     of the thing being synced, which does not change when its label does.
///
///     Fixing the key without carrying values across would itself be the reset it prevents, once for
///     everyone, so the two go together.
/// </summary>
public static class ToggleBinding
{
    /// <summary>The F12 section these live under. Changing it orphans every saved choice.</summary>
    public const string Section = "Synced Paths";

    /// <summary>The key a sync path's toggle is stored under.</summary>
    private static string KeyFor(SyncPath syncPath) => syncPath.Path.Replace("\\", "/");

    /// <summary>
    ///     Is this sync path already present on disk? Only consulted to seed an opt-in path's first
    ///     default, so a mod the player installed by hand is not immediately offered for removal.
    /// </summary>
    public static bool InstalledLocally(string gameRoot, SyncPath syncPath)
    {
        if (!InstallPath.TryResolve(gameRoot, syncPath.Path, out string full))
        {
            return false;
        }

        return File.Exists(full) || (Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any());
    }

    /// <summary>What that toggle used to be stored under.</summary>
    private static string LegacyKeyFor(SyncPath syncPath) => syncPath.Name.Replace("\\", "/");

    /// <summary>
    ///     Keys already written to the config file, read from the file itself.
    ///
    ///     BepInEx only exposes settings that have been bound, and nothing is bound yet when this
    ///     runs — a value saved by a previous launch is still just a line in a file. Binding to find
    ///     out would answer the wrong question: an absent key returns the default that was passed in,
    ///     which is indistinguishable from a saved value that happens to equal it.
    ///
    ///     The format is <c>key = value</c> under a <c>[Section]</c> header, with keys written
    ///     verbatim, so splitting on the first <c>" = "</c> is enough.
    /// </summary>
    internal static HashSet<string> SavedKeys(string configText, string section)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var inSection = false;

        foreach (string rawLine in configText.Split('\n'))
        {
            string line = rawLine.Trim();

            if (line.StartsWith("[", StringComparison.Ordinal) && line.EndsWith("]", StringComparison.Ordinal))
            {
                inSection = line == $"[{section}]";
                continue;
            }

            if (!inSection || line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal))
            {
                continue;
            }

            int split = line.IndexOf(" = ", StringComparison.Ordinal);
            if (split > 0)
            {
                keys.Add(line.Substring(0, split));
            }
        }

        return keys;
    }

    /// <summary>
    ///     For each sync path with a saved choice under its old name-key and none under its
    ///     path-key, read the old value, drop the stale line, and return the value for the caller to
    ///     bind as that toggle's default.
    ///
    ///     Runs once per install, before anything is bound. Any trouble reading the file costs the
    ///     player their toggle defaults and nothing else, which is exactly the old behaviour, so it
    ///     is never worth failing a launch over.
    /// </summary>
    /// <returns>Sync path to the value carried across. Empty when there is nothing to carry.</returns>
    public static Dictionary<string, bool> CarryOver(
        ConfigFile config, List<SyncPath> syncPaths, Action<string> report)
    {
        var carried = new Dictionary<string, bool>(StringComparer.Ordinal);

        if (!File.Exists(config.ConfigFilePath))
        {
            return carried;
        }

        HashSet<string> saved;
        try
        {
            saved = SavedKeys(File.ReadAllText(config.ConfigFilePath), Section);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            report($"NarcoNet: could not read saved F12 settings ({e.Message}). Toggles start at their defaults.");
            return carried;
        }

        foreach (SyncPath syncPath in syncPaths)
        {
            string key = KeyFor(syncPath);
            string legacyKey = LegacyKeyFor(syncPath);

            // Nothing to do when the name was never distinct from the path, when the new key is
            // already written, or when there is no old value to bring across.
            if (key == legacyKey || saved.Contains(key) || !saved.Contains(legacyKey))
            {
                continue;
            }

            ConfigDefinition legacy = new(Section, legacyKey);
            ConfigEntry<bool> existing = config.Bind(legacy, false);
            carried[syncPath.Path] = existing.Value;
            config.Remove(legacy);

            report($"NarcoNet: '{legacyKey}' is now stored as '{key}' — your setting ({existing.Value}) was kept.");
        }

        return carried;
    }

    /// <summary>
    ///     Bind one sync path's toggle.
    ///
    ///     Keyed by path, labelled with the admin's name: relabelling a mod changes what a player
    ///     reads without touching what they chose. A path the player has no say over is drawn as a
    ///     line of text rather than a checkbox — a control that cannot be operated is worse than no
    ///     control, because it invites a click that silently does nothing.
    /// </summary>
    public static ConfigEntry<bool> Bind(
        ConfigFile config, SyncPath syncPath, Dictionary<string, bool> carried, bool installedLocally)
    {
        return config.Bind(
            Section,
            KeyFor(syncPath),
            carried.TryGetValue(syncPath.Path, out bool value) ? value : DefaultFor(syncPath, installedLocally),
            new ConfigDescription(
                DescriptionFor(syncPath),
                null,
                new ConfigurationManagerAttributes
                {
                    DispName = syncPath.Name,
                    ReadOnly = !syncPath.IsChoice,
                    HideDefaultButton = !syncPath.IsChoice,
                    CustomDrawer = syncPath.IsChoice ? null : PinnedDrawer,
                }));
    }

    /// <summary>
    ///     Does this sync path get synced, given the toggle's saved value?
    ///
    ///     The saved value only counts when the player actually has a say. A pinned path is synced
    ///     whatever the file says: a <c>false</c> left there by hand, or by an F12 menu that drew a
    ///     live checkbox where it should not have, must not stop it syncing — let alone uninstall it.
    ///     A retired path is left to its toggle, as before; uninstalling it is handled elsewhere.
    /// </summary>
    public static bool IsSynced(SyncPath syncPath, bool toggleValue) =>
        toggleValue || syncPath.Enforced || (!syncPath.IsChoice && !syncPath.Retired);

    /// <summary>
    ///     What the toggle starts at, the first time it is bound and never after.
    ///
    ///     An opt-in path the player already has is defaulted ON. The mod is installed either way,
    ///     and starting it off would offer to remove something they never asked to lose — most
    ///     likely a mod they installed by hand before the admin offered it.
    /// </summary>
    private static bool DefaultFor(SyncPath syncPath, bool installedLocally) =>
        syncPath.Enabled || installedLocally;

    private static string DescriptionFor(SyncPath syncPath)
    {
        if (!syncPath.IsChoice)
        {
            return $"Synced from {KeyFor(syncPath)}. The server pins this one; it is shown so you can see it.";
        }

        // Said plainly because unticking deletes files. Only what NarcoNet installed goes, and only
        // while Delete Removed Files is on; anything the player put there themselves is kept.
        return $"Sync files from {KeyFor(syncPath)}. Untick to uninstall: on the next launch, files "
               + "NarcoNet installed here are removed (unless Delete Removed Files is off). Files you "
               + "added yourself are kept.";
    }

    /// <summary>
    ///     Drawn in place of the checkbox for a path the server pins. The mod's name is already in
    ///     the left-hand column, so repeating it here just reads as a stutter.
    /// </summary>
    private static void PinnedDrawer(ConfigEntryBase _) =>
        UnityEngine.GUILayout.Label("Enforced by the server — always synced.", UnityEngine.GUILayout.ExpandWidth(true));
}
