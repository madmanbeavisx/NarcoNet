using System.Text.Json;

namespace NarcoNet.Utilities.Settings;

/// <summary>
///     Takes over from the "Server Settings" plugin that SPT Server Manager sent to players before
///     NarcoNet had settings of its own.
/// </summary>
public static class ServerSettingsTakeover
{
    private const string OldNotes = "ServerSettings.received.json";
    private const string OldPlugin = "BepInEx/plugins/ServerSettings";
    private const string OldPatcher = "BepInEx/patchers/ServerSettings";
    private const string OldRules = $"{OldPlugin}/rules.json";

    /// <summary>
    ///     The starting values this PC was given, with the old plugin's notes. Null means that starting
    ///     values have to wait, see <see cref="ReceivedValues.Load"/>.
    /// </summary>
    /// <param name="gameRoot">The folder with BepInEx and NarcoNet_Data.</param>
    /// <param name="server">The server ID whose starting values are tracked.</param>
    /// <param name="managerId">Null if there is nothing to take over.</param>
    /// <param name="log">Receives warnings when notes cannot be read or written.</param>
    public static ReceivedValues? LoadNotes(string gameRoot, string server, string? managerId, Action<string> log)
    {
        string file = Path.Combine(gameRoot, NarcoNetConstants.DataDirectoryName, ReceivedValues.FileName);
        ReceivedValues? received = ReceivedValues.Load(file, log);
        if (received is null || managerId is null || received.HasTakenOver(managerId))
        {
            return received;
        }

        if (!CopyNotes(Path.Combine(gameRoot, NarcoNetConstants.ClientConfigDirectory), managerId, server, received, log))
        {
            return null;
        }

        received.Save(file, log);
        return received;
    }

    /// <summary>Copies the notes of that manager once. The old list stays, since other servers may still use it.</summary>
    /// <returns>False if the list cannot be read now, so that it is tried again next time.</returns>
    public static bool CopyNotes(string configFolder, string managerId, string server, ReceivedValues received, Action<string> log)
    {
        if (received.HasTakenOver(managerId))
        {
            return true;
        }

        try
        {
            string file = Path.Combine(configFolder, OldNotes);
            if (File.Exists(file))
            {
                received.Note(server, Read(File.ReadAllText(file), managerId));
            }
        }
        catch (Exception e)
        {
            log($"NarcoNet: starting values have to wait, the list of those you got before cannot be opened: {e.Message}");
            return false;
        }

        received.NoteTakenOver(managerId);
        return true;
    }

    /// <summary>
    ///     Whether the old plugin is still there and works for this manager. NarcoNet then waits until it
    ///     is gone, so that the two do not put back each other's values.
    /// </summary>
    public static bool IsStillAtWork(string gameRoot, string? managerId) => managerId is not null && Same(Owner(gameRoot), managerId);

    /// <summary>
    ///     The old plugin's files that can go. Empty if they belong to another server, or if the server
    ///     still sends them.
    /// </summary>
    /// <param name="gameRoot">The folder with BepInEx and NarcoNet_Data.</param>
    /// <param name="managerId">The manager ID whose old plugin files may be removed.</param>
    /// <param name="isListed">Whether the server still has a file, by its path in the game folder.</param>
    public static IReadOnlyList<string> FilesToRemove(string gameRoot, string managerId, Func<string, bool> isListed)
    {
        if (File.Exists(Path.Combine(gameRoot, OldRules)) && !Same(Owner(gameRoot), managerId))
        {
            return [];
        }

        List<string> files =
        [
            .. from folder in new[] { OldPlugin, OldPatcher }
            let path = Path.Combine(gameRoot, folder)
            where Directory.Exists(path)
            from file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
            select Path.GetRelativePath(gameRoot, file).Replace('\\', '/'),
        ];

        return files.Any(isListed) ? [] : files;
    }

    /// <summary>
    ///     Removes the old plugin's folders if no file is left in them, as NarcoNet 2.2.0 left them behind.
    /// </summary>
    /// <param name="gameRoot">The folder with BepInEx and NarcoNet_Data.</param>
    /// <param name="stays">Whether a folder has to stay, by its path in the game folder.</param>
    /// <returns>The folders that are gone.</returns>
    public static IReadOnlyList<string> RemoveEmptyFolders(string gameRoot, Func<string, bool> stays)
    {
        List<string> gone = [];
        foreach (string folder in new[] { OldPlugin, OldPatcher })
        {
            string path = Path.Combine(gameRoot, folder);
            try
            {
                if (!Directory.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)
                    || Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Any())
                {
                    continue;
                }

                // The deepest first, one at a time: a file that arrives meanwhile then keeps its folder.
                List<string> all = [path, .. Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories)];
                if (all.Any(each => stays(Path.GetRelativePath(gameRoot, each).Replace('\\', '/'))))
                {
                    continue;
                }

                foreach (string each in all.OrderByDescending(each => each.Length))
                {
                    Directory.Delete(each);
                }

                gone.Add(folder);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Tried again at the next start.
            }
        }

        return gone;
    }

    /// <summary>The manager that made the old plugin's rules, or null if they do not tell.</summary>
    private static string? Owner(string gameRoot)
    {
        try
        {
            string file = Path.Combine(gameRoot, OldRules);
            return File.Exists(file) ? JsonSerializer.Deserialize<Rules>(File.ReadAllText(file))?.Server : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static IEnumerable<SettingRule> Read(string json, string managerId)
    {
        List<Received?>? list;
        try
        {
            list = JsonSerializer.Deserialize<List<Received?>>(json);
        }
        catch (JsonException)
        {
            return []; // Damaged for good, which the old plugin took for an empty one as well.
        }

        List<SettingRule> rules = [];
        foreach (Received? one in list ?? [])
        {
            if (one is { File: { } file, Section: { } section, Key: { } key } && Same(one.Server, managerId))
            {
                rules.Add(new SettingRule(file, section, key, null, SettingRuleKind.Start, one.Round, MenuChoice.Shown));
            }
        }

        return rules;
    }

    private static bool Same(string? left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private sealed record Received(string? File, string? Section, string? Key, int Round, string? Server);

    private sealed record Rules(string? Server);
}
