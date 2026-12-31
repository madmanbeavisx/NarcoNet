using System.Text.RegularExpressions;

using NarcoNet.Utilities;

namespace NarcoNet;

using SyncPathModFiles = Dictionary<string, Dictionary<string, ModFile>>;

/// <summary>
///     The rules for files a player is given once and for files of the player's group.
///
///     They change the two listings before they are compared, so the comparison itself knows nothing
///     of them. A file that is to be left alone is made to look the same on both sides.
/// </summary>
public static class ListingRules
{
    /// <summary>
    ///     Stands in for a sync path when group files are taken out. Not a path that can exist, so it
    ///     never meets a real one.
    /// </summary>
    public const string GroupPath = "NarcoNet: group files";

    /// <summary>The same for the files of the plugin that NarcoNet's own settings replace.</summary>
    public const string OldSettingsPath = "NarcoNet: Server Settings";

    /// <summary>
    ///     Moves files to a stand-in path that is taken out as a whole, so that no other path deals with
    ///     them as well.
    /// </summary>
    public static void TakeOut(SyncPathModFiles local, string standIn, IReadOnlyCollection<string> files)
    {
        HashSet<string> names = files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (Dictionary<string, ModFile> listed in local.Values)
        {
            foreach (string file in listed.Keys.Where(file => names.Contains(file.Replace('\\', '/'))).ToList())
            {
                listed.Remove(file);
            }
        }

        local[standIn] = files.ToDictionary(file => file, _ => new ModFile(string.Empty), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Takes excluded files out of a listing that was made before the exclusions were known.</summary>
    public static void LeaveOut(SyncPathModFiles local, List<Regex> exclusions)
    {
        foreach (Dictionary<string, ModFile> files in local.Values)
        {
            foreach (string file in files.Keys.Where(file => Sync.IsExcluded(exclusions, file)).ToList())
            {
                files.Remove(file);
            }
        }
    }

    /// <summary>Apply the rules to both listings.</summary>
    /// <param name="local">What this install holds, by sync path.</param>
    /// <param name="remote">
    ///     What the server lists, before the player's own exclusions are taken out of it: a file the
    ///     player excluded is still one the server offers.
    /// </param>
    /// <param name="record">What this player was given before. Updated with what can be told already.</param>
    /// <param name="server">The server's ID.</param>
    /// <param name="playerKnown">Whether the server could tell who is asking.</param>
    /// <param name="recordReadable">False when there was a record and it was damaged.</param>
    /// <param name="existsOnDisk">Whether a file is there, listed or not.</param>
    /// <param name="switchedOff">
    ///     Sync paths the server has but was not asked about, because the player switched them off or
    ///     the server retired them. Their uninstall deals with the files under them.
    /// </param>
    /// <returns>Files of a group this player is no longer in, which are to be removed.</returns>
    public static List<string> Apply(
        SyncPathModFiles local,
        SyncPathModFiles remote,
        Delivered record,
        string server,
        bool playerKnown,
        bool recordReadable,
        Func<string, bool> existsOnDisk,
        IReadOnlyCollection<string> switchedOff)
    {
        var mine = new Dictionary<string, (string SyncPath, ModFile File)>(StringComparer.OrdinalIgnoreCase);
        foreach ((string syncPath, Dictionary<string, ModFile> files) in local)
        {
            foreach ((string file, ModFile held) in files)
            {
                mine.TryAdd(file, (syncPath, held));
            }
        }

        // Signed in here before and not now. A file may be first-time only for their group.
        bool notNow = !playerKnown && record.ExclusionsOf(server) != null;

        foreach (Dictionary<string, ModFile> files in remote.Values)
        {
            foreach ((string file, ModFile offered) in files
                         .Where(entry => entry.Value.Once > 0 || (notNow && record.RoundOf(server, entry.Key) > 0)).ToList())
            {
                ModFile? held = mine.TryGetValue(file, out (string, ModFile File) entry) ? entry.File : null;

                if (!IsDue(file, offered, held, record, server, recordReadable, existsOnDisk))
                {
                    // An empty hash is the contract's "nothing to compare", which both leaves the
                    // file alone and keeps it from counting as one the server dropped.
                    files[file] = offered with { Hash = held?.Hash ?? string.Empty };
                }
            }
        }

        HashSet<string> listed = Listed(remote);

        // Of any server: one that does not have the file would delete the player's copy, and the one
        // that gave it would not give it again.
        foreach (string file in record.OnceFilesOfAnyServer().Where(file => !listed.Contains(file)))
        {
            Overlook(file);
        }

        var lost = new List<string>();
        foreach (string file in record.GroupFiles(server).Where(file => !listed.Contains(file)))
        {
            if (IsUnder(switchedOff, file) && !IsUnder(remote.Keys, file))
            {
                continue;
            }

            Overlook(file);

            if (playerKnown && record.RoundOf(server, file) == 0 && existsOnDisk(file))
            {
                lost.Add(file);
            }
        }

        return lost;

        void Overlook(string file)
        {
            if (mine.TryGetValue(file, out (string SyncPath, ModFile) entry))
            {
                Dictionary<string, ModFile> files = local[entry.SyncPath];
                foreach (string spelling in files.Keys.Where(key => Same(key, file)).ToList())
                {
                    files.Remove(spelling);
                }
            }
        }
    }

    /// <summary>
    ///     The exclusions to sync with. A server that does not know who is asking sends only what
    ///     applies to everyone, so the ones it sent when it did still hold: they may be the player's
    ///     group's, and what they protect would be replaced or removed.
    /// </summary>
    public static List<string> Exclusions(
        IReadOnlyCollection<string> served, Delivered record, string server, bool playerKnown)
    {
        if (!playerKnown)
        {
            return [.. served.Union(record.ExclusionsOf(server) ?? [])];
        }

        record.SetExclusions(server, served);

        return [.. served];
    }

    /// <summary>Whether a first-time file is to be fetched, noting what is already settled.</summary>
    private static bool IsDue(
        string file,
        ModFile offered,
        ModFile? held,
        Delivered record,
        string server,
        bool recordReadable,
        Func<string, bool> existsOnDisk)
    {
        if (offered.Hash.Length == 0)
        {
            return false;
        }

        // Without the record there is no telling a new file from one the player deleted, so all of
        // them count as given. A higher round still reaches everyone.
        if (!recordReadable)
        {
            record.SetRound(server, file, offered.Once);

            return false;
        }

        bool present = held != null || existsOnDisk(file);
        int given = Math.Max(record.RoundOf(server, file), present ? 1 : 0);

        // Already what this round would bring.
        if (held != null && held.Hash == offered.Hash)
        {
            given = Math.Max(given, offered.Once);
        }

        if (given > 0)
        {
            record.SetRound(server, file, given);
        }

        return offered.Once > given;
    }

    /// <summary>Note what a finished sync has given the player.</summary>
    /// <param name="remote">The server's listing, after <see cref="Apply"/>.</param>
    /// <param name="fetched">
    ///     The files that were downloaded. One the player declined is not among them, and is offered again.
    /// </param>
    /// <param name="record">What this player was given before. Updated.</param>
    /// <param name="server">The server's ID.</param>
    /// <param name="playerKnown">Whether the server could tell who is asking.</param>
    /// <param name="existsOnDisk">Whether a file is there, listed or not.</param>
    public static void Note(
        SyncPathModFiles remote,
        IReadOnlySet<string> fetched,
        Delivered record,
        string server,
        bool playerKnown,
        Func<string, bool> existsOnDisk)
    {
        List<KeyValuePair<string, ModFile>> listed = [.. remote.Values.SelectMany(files => files)];

        foreach ((string file, ModFile offered) in listed.Where(entry => entry.Value.Once > 0 && fetched.Contains(entry.Key)))
        {
            record.SetRound(server, file, offered.Once);
        }

        HashSet<string> names = Listed(remote);

        // Kept while it is on disk: a removal can wait for the next start, or fail, and is then
        // tried again. For an unknown player nothing is dropped at all.
        IEnumerable<string> earlier = record.GroupFiles(server)
            .Where(file => !playerKnown || (!names.Contains(file) && existsOnDisk(file)));

        IEnumerable<string> current = listed
            .Where(entry => entry.Value.Group && (fetched.Contains(entry.Key) || existsOnDisk(entry.Key)))
            .Select(entry => entry.Key);

        record.SetGroupFiles(server, [.. earlier, .. current]);
    }

    private static HashSet<string> Listed(SyncPathModFiles remote) =>
        remote.Values.SelectMany(files => files.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the server still has a file, or cannot be asked because the player switched its path off.</summary>
    public static bool MayBeListed(SyncPathModFiles remote, IReadOnlyCollection<string> switchedOff, string file) =>
        Listed(remote).Contains(file) || IsUnder(switchedOff, file);

    private static bool IsUnder(IEnumerable<string> syncPaths, string file) =>
        syncPaths.Select(path => path.Replace('\\', '/').TrimEnd('/')).Any(path =>
            Same(path, file) || file.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase));

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
