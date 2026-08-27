using NarcoNet.Server.Utilities;

using NarcoNet.Utilities;

namespace NarcoNet.Server.Services;

/// <summary>
///     One sync path this server has served, and when it was last configured.
///
///     <paramref name="LastPresentUtc" /> is the last time the path resolved to something on disk,
///     or null if it never has. Being configured is not the same as having files: an opt-in entry
///     for a mod the admin does not have is recorded every start and has never served anything.
/// </summary>
public sealed record ServedPath(string Path, string Name, DateTime LastSeenUtc, DateTime? LastPresentUtc = null);

/// <summary>
///     What the server offered last time it started, so a path that has since been retired can be
///     advertised one last time as empty — which is what tells clients to uninstall their copies.
///
///     Without this, deleting a mod from the config and from disk simply stops mentioning it, and
///     every client that already has it keeps it forever. There is no other moment to say
///     "this is gone": the client only ever learns about paths the server currently lists.
///
///     Pure and static so the rules can be tested without a filesystem or a server. The caller owns
///     reading and writing the file.
/// </summary>
public static class ServedPaths
{
    /// <summary>Lives in the mod's own data folder, which NarcoNet already excludes from sync.</summary>
    public const string FileName = "served-paths.json";

    /// <summary>
    ///     How long a retired path keeps being advertised. A client that has not connected within
    ///     this window keeps the mod; the alternative is advertising every mod ever removed for the
    ///     life of the server, and a list that only grows is its own kind of wrong.
    /// </summary>
    public static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(30);

    /// <summary>
    ///     Work out which retired paths to advertise, and what to write back.
    /// </summary>
    /// <param name="previous">The record as it was read from disk. Empty when there is none.</param>
    /// <param name="configured">Sync paths in the config right now.</param>
    /// <param name="existsOnDisk">
    ///     Whether a path still has anything behind it. A path dropped from the config but still on
    ///     disk is not retired — it is being served by a catch-all above it now, and telling clients
    ///     to delete it would fight whatever is serving it.
    /// </param>
    /// <param name="now">Clock, for the retention window.</param>
    /// <returns>Paths to advertise as retired, and the record to write back.</returns>
    public static (List<SyncPath> Tombstones, List<ServedPath> Record) Resolve(
        IReadOnlyList<ServedPath> previous,
        IReadOnlyList<SyncPath> configured,
        Func<string, bool> existsOnDisk,
        DateTime now)
    {
        var configuredPaths = new HashSet<string>(
            configured.Select(sp => PathHelper.ToUnixPath(sp.Path)), StringComparer.OrdinalIgnoreCase);

        var tombstones = new List<SyncPath>();
        var record = new List<ServedPath>();

        // Everything currently configured is recorded afresh, so its clock restarts.
        foreach (SyncPath syncPath in configured)
        {
            string path = PathHelper.ToUnixPath(syncPath.Path);

            record.Add(new ServedPath(
                path,
                syncPath.Name,
                now,
                existsOnDisk(path) ? now : LastPresent(previous, path)));
        }

        foreach (ServedPath entry in previous)
        {
            string path = PathHelper.ToUnixPath(entry.Path);

            // Still configured: already recorded above, and not retired.
            if (configuredPaths.Contains(path))
            {
                continue;
            }

            // Gone from the config but still on disk. Something else is serving those files now, so
            // "delete your copy" would be the wrong instruction.
            if (existsOnDisk(path))
            {
                continue;
            }

            if (now - entry.LastSeenUtc >= RetentionPeriod)
            {
                continue;
            }

            // Configured once but never with files behind it — an opt-in entry for a mod this server
            // does not have, since deleted. No client was ever sent anything, so "uninstall it" is an
            // instruction about nothing, and it would be given to every client for the whole window.
            if (entry.LastPresentUtc is null)
            {
                continue;
            }

            tombstones.Add(new SyncPath(
                Path: path,
                Name: entry.Name,
                Enabled: true,
                Enforced: false,
                Silent: false,
                RestartRequired: true,
                Optional: false,
                Retired: true));

            // Kept in the record at its original timestamp, so the retention window counts from
            // when the path was last actually served rather than restarting every boot.
            record.Add(entry with { Path = path });
        }

        return (tombstones, record);
    }

    /// <summary>
    ///     Has this server ever had files behind this path?
    ///
    ///     What tells "the admin never had this mod" apart from "the admin had it and the files are
    ///     gone" — the two cases an <c>enabled: auto</c> path resolves in opposite directions.
    /// </summary>
    public static bool HasServed(IReadOnlyList<ServedPath> previous, string path) =>
        LastPresent(previous, PathHelper.ToUnixPath(path)) is not null;

    private static DateTime? LastPresent(IReadOnlyList<ServedPath> previous, string path) =>
        previous.FirstOrDefault(entry =>
            PathHelper.ToUnixPath(entry.Path).Equals(path, StringComparison.OrdinalIgnoreCase))?.LastPresentUtc;
}
