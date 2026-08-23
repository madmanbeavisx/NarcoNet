using Newtonsoft.Json;

using SPT.Common.Utils;

namespace NarcoNet;

/// <summary>
///     Which files NarcoNet put into this install, per sync path.
///
///     It answers one question nothing else can: when a file under a sync path is not on the server,
///     did NarcoNet put it there, or did the player? Ordinary syncing never has to ask — for a path
///     the server is actively describing, a local file missing from its listing is a removal either
///     way. Two cases do:
///
///     <list type="bullet">
///       <item>the player unticks a path, so the server is no longer asked about it at all;</item>
///       <item>the server retires a path, and advertises it empty on purpose.</item>
///     </list>
///
///     In both, "delete everything under this path" is the naive reading, and it would take the
///     player's own mods with it.
///
///     Shared with the standalone client, which reads and writes the same file — hence the lowercase
///     JSON names, which are what Go writes.
/// </summary>
public sealed class InstalledFiles
{
    /// <summary>Sync path to the files the server offered under it, at the end of the last sync.</summary>
    [JsonProperty("paths")]
    public Dictionary<string, List<string>> Paths { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Does the record say NarcoNet installed this file under this sync path?</summary>
    public bool Owns(string syncPath, string file)
    {
        return Paths.TryGetValue(syncPath, out List<string>? files)
               && files.Contains(file, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Has NarcoNet ever synced this path? A path it has not seen holds nothing of ours, so
    ///     nothing under it is ours to remove — however the files got there.
    /// </summary>
    public bool Knows(string syncPath) => Paths.ContainsKey(syncPath);

    public void Set(string syncPath, IEnumerable<string> files) =>
        Paths[syncPath] = files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();

    public void Forget(string syncPath) => Paths.Remove(syncPath);

    /// <summary>
    ///     Read the record, treating anything unreadable as empty.
    ///
    ///     Empty is the safe direction: it vouches for nothing, so nothing is removed on its say-so.
    ///     A corrupt record must cost a cleanup, never cause a deletion.
    /// </summary>
    public static InstalledFiles Load(string path, Action<string> report)
    {
        if (!File.Exists(path))
        {
            return new InstalledFiles();
        }

        try
        {
            InstalledFiles? loaded = Json.Deserialize<InstalledFiles>(File.ReadAllText(path));
            if (loaded == null)
            {
                return new InstalledFiles();
            }

            // Newtonsoft rebuilds the dictionary with its own comparer, so the case-insensitivity
            // this type is declared with does not survive a round trip.
            loaded.Paths = new Dictionary<string, List<string>>(loaded.Paths, StringComparer.OrdinalIgnoreCase);
            return loaded;
        }
        catch (Exception e)
        {
            report($"NarcoNet: could not read '{path}' ({e.Message}). Nothing will be uninstalled this run.");
            return new InstalledFiles();
        }
    }

    /// <summary>
    ///     Write the record. Called only once a sync has finished, so a run that failed partway
    ///     leaves the previous record standing rather than claiming files it never installed.
    /// </summary>
    public static void Save(string path, InstalledFiles record, Action<string> report)
    {
        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, Json.Serialize(record));
        }
        catch (Exception e)
        {
            report($"NarcoNet: could not record what was installed ({e.Message}). "
                   + "A later attempt to uninstall these will leave them in place.");
        }
    }
}
