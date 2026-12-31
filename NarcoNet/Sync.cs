using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;

using NarcoNet.Utilities;

namespace NarcoNet;

using SyncPathFileList = Dictionary<string, List<string>>;
using SyncPathModFiles = Dictionary<string, Dictionary<string, ModFile>>;

public static class Sync
{
    /// <summary>
    ///     A remote entry worth acting on: a file, and one the server could read.
    ///
    ///     An empty hash means it could not, so there is nothing to compare against and nothing to
    ///     download. The entry stays in the listing, which keeps the file out of the removals.
    /// </summary>
    private static bool IsSyncable(ModFile file) => !file.Directory && !string.IsNullOrEmpty(file.Hash);

    public static SyncPathFileList GetAddedFiles(List<SyncPath> syncPaths, SyncPathModFiles localModFiles,
        SyncPathModFiles remoteModFiles)
    {
        return syncPaths
            .Select(syncPath => new KeyValuePair<string, List<string>>(
                syncPath.Path,
                remoteModFiles[syncPath.Path]
                    .Where(kvp => IsSyncable(kvp.Value))
                    .Select(kvp => kvp.Key)
                    .Except(
                        localModFiles.TryGetValue(syncPath.Path, out Dictionary<string, ModFile>? modFiles)
                            ? modFiles.Keys
                            : [], StringComparer.OrdinalIgnoreCase)
                    .ToList()
            ))
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
    }

    public static SyncPathFileList GetUpdatedFiles(
        List<SyncPath> syncPaths,
        SyncPathModFiles localModFiles,
        SyncPathModFiles remoteModFiles
    )
    {
        return syncPaths
            .Select(syncPath =>
            {
                if (!localModFiles.TryGetValue(syncPath.Path, out Dictionary<string, ModFile>? localPathFiles))
                {
                    return new KeyValuePair<string, List<string>>(syncPath.Path, []);
                }

                IEnumerable<string> query = remoteModFiles[syncPath.Path]
                    .Where(kvp => IsSyncable(kvp.Value))
                    .Select(kvp => kvp.Key)
                    .Intersect(localPathFiles.Keys, StringComparer.OrdinalIgnoreCase);

                query = query.Where(file =>
                {
                    // Find the actual key in localPathFiles (case-insensitive)
                    string? localKey = localPathFiles.Keys.FirstOrDefault(k => string.Equals(k, file, StringComparison.OrdinalIgnoreCase));
                    return localKey == null || remoteModFiles[syncPath.Path][file].Hash != localPathFiles[localKey].Hash;
                });

                return new KeyValuePair<string, List<string>>(syncPath.Path, query.ToList());
            })
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
    }

    /// <summary>
    ///     Local files the server does not have, per sync path.
    ///
    ///     <paramref name="uninstall"/> names the paths being taken out rather than kept in step —
    ///     unticked by the player, or retired by the server. Their removals come from the
    ///     installed-files record instead of from the server's listing, which for these paths is
    ///     empty or absent by design.
    /// </summary>
    public static SyncPathFileList GetRemovedFiles(
        List<SyncPath> syncPaths,
        SyncPathModFiles localModFiles,
        SyncPathModFiles remoteModFiles,
        UninstallSet? uninstall = null
    )
    {
        return syncPaths
            .Select(syncPath =>
            {
                if (!localModFiles.TryGetValue(syncPath.Path, out Dictionary<string, ModFile>? localPathFiles))
                {
                    return new KeyValuePair<string, List<string>>(syncPath.Path, []);
                }

                if (uninstall != null && uninstall.Covers(syncPath.Path))
                {
                    // Everything under the path looks removable once the server stops being asked
                    // about it, and most of it may be the player's. Only what the record vouches
                    // for is ours to delete.
                    return new KeyValuePair<string, List<string>>(
                        syncPath.Path,
                        localPathFiles.Keys.Where(file => uninstall.Owns(syncPath.Path, file)).ToList());
                }

                IEnumerable<string> query = localPathFiles.Keys.Except(remoteModFiles[syncPath.Path].Keys, StringComparer.OrdinalIgnoreCase);

                return new KeyValuePair<string, List<string>>(syncPath.Path, query.ToList());
            })
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
    }

    /// <summary>
    ///     The sync paths being uninstalled this run, and the record that says which of their files
    ///     are NarcoNet's to remove.
    /// </summary>
    public sealed class UninstallSet(HashSet<string> paths, Func<string, string, bool> owns)
    {
        public bool Covers(string syncPath) => paths.Contains(syncPath);

        public bool Owns(string syncPath, string file) => owns(syncPath, file);
    }

    /// <summary>
    ///     Find sync paths where the server advertised nothing at all while we hold files locally.
    ///     Removals are "local files the server does not have", so such a path asks us to delete
    ///     every file under it — which is what a missing or misconfigured sync path on the server
    ///     looks like, not a cleanup someone asked for. For a path rooted in game-owned data that
    ///     would brick the install, so the caller drops these removals unless the user opts in.
    /// </summary>
    /// <returns>Paths whose removals should be suppressed, with the file count that was spared.</returns>
    public static Dictionary<string, int> FindFullWipes(
        List<SyncPath> syncPaths,
        SyncPathModFiles localModFiles,
        SyncPathModFiles remoteModFiles,
        SyncPathFileList removedFiles,
        UninstallSet? uninstall = null
    )
    {
        var wipes = new Dictionary<string, int>();

        foreach (SyncPath syncPath in syncPaths)
        {
            if (!removedFiles.TryGetValue(syncPath.Path, out List<string>? removals) || removals.Count == 0)
            {
                continue;
            }

            // A path being uninstalled is empty server-side on purpose, which is exactly what this
            // guard exists to refuse — so it has to be told apart. The record already limited these
            // removals to files NarcoNet installed, which is a stronger guarantee than the guard's.
            if (uninstall != null && uninstall.Covers(syncPath.Path))
            {
                continue;
            }

            // Only a *complete* absence server-side is treated as suspicious. A server that still
            // advertises some files under the path is doing a normal, partial cleanup.
            if (remoteModFiles.TryGetValue(syncPath.Path, out Dictionary<string, ModFile>? remotePathFiles)
                && remotePathFiles.Count > 0)
            {
                continue;
            }

            if (!localModFiles.TryGetValue(syncPath.Path, out Dictionary<string, ModFile>? localPathFiles)
                || localPathFiles.Count == 0)
            {
                continue;
            }

            wipes[syncPath.Path] = removals.Count;
        }

        return wipes;
    }

    public static SyncPathFileList GetCreatedDirectories(
        string basePath,
        List<SyncPath> syncPaths,
        SyncPathModFiles localModFiles,
        SyncPathModFiles remoteModFiles
    )
    {
        return syncPaths
            .Select(syncPath =>
            {
                return new KeyValuePair<string, List<string>>(
                    syncPath.Path,
                    remoteModFiles[syncPath.Path]
                        .Where(kvp => kvp.Value.Directory)
                        .Select(kvp => kvp.Key)
                        .Except(localModFiles[syncPath.Path].Keys, StringComparer.OrdinalIgnoreCase)
                        .Where(dir => !Directory.Exists(Path.Combine(basePath, dir)))
                        .ToList()
                );
            })
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
    }

    private static List<string> GetFilesInDirectory(string basePath, string directory, List<Regex> exclusions)
    {
        if (File.Exists(directory))
        {
            return [directory];
        }

        if (!Directory.Exists(directory))
        {
            return [];
        }

        return Directory
            .GetFiles(directory, "*", SearchOption.TopDirectoryOnly)
            .Where(file => !IsExcluded(exclusions, file.Replace($"{basePath}{Path.DirectorySeparatorChar}", "")))
            .Concat(
                Directory
                    .GetDirectories(directory, "*", SearchOption.TopDirectoryOnly)
                    .Where(subDir => !IsExcluded(exclusions, subDir.Replace($"{basePath}{Path.DirectorySeparatorChar}", "")))
                    .SelectMany(subDir => Directory.GetFileSystemEntries(subDir).Length == 0
                        ? [subDir]
                        : GetFilesInDirectory(basePath, subDir, exclusions))
            )
            .ToList();
    }

    public static async Task<SyncPathModFiles> HashLocalFiles(
        string basePath,
        List<SyncPath> syncPaths,
        List<Regex> remoteExclusions,
        List<Regex> localExclusions
    )
    {
        Stopwatch watch = Stopwatch.StartNew();
        // Use ConcurrentDictionary with case-insensitive comparison (matching Windows FS behavior)
        // to deduplicate files across overlapping sync paths. Keyed on normalized absolute paths
        // to avoid mixed-slash mismatches from Path.Combine preserving forward slashes in config
        // paths while Directory.GetDirectories uses backslashes for discovered subdirectories.
        ConcurrentDictionary<string, byte> processedFiles = new(StringComparer.OrdinalIgnoreCase);
        SemaphoreSlim limitOpenFiles = new(1024);

        SyncPathModFiles results = new();

        foreach (SyncPath syncPath in syncPaths)
        {
            string path = Path.Combine(basePath, syncPath.Path);

            List<Regex> exclusionsToUse = [.. remoteExclusions, .. (syncPath.Enforced ? [] : localExclusions)];
            results[syncPath.Path] = (
                await Task.WhenAll(
                    GetFilesInDirectory(basePath, path, exclusionsToUse)
                        .Where(file => processedFiles.TryAdd(
                            file.Replace('/', Path.DirectorySeparatorChar), 0))
                        .AsParallel()
                        .Select(async file =>
                            {
                                await limitOpenFiles.WaitAsync();
                                try
                                {
                                    ModFile modFile = await CreateModFile(file);

                                    // Convert absolute path back to gameroot-relative path with forward slashes
                                    string pathFromGameRoot = file.Replace($"{basePath}{Path.DirectorySeparatorChar}", "");
                                    string relativePath = pathFromGameRoot.Replace(Path.DirectorySeparatorChar, '/');
                                    return new KeyValuePair<string, ModFile>(relativePath, modFile);
                                }
                                finally
                                {
                                    limitOpenFiles.Release();
                                }
                            }
                        )
                )
            ).ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.OrdinalIgnoreCase);
        }

        watch.Stop();
        NarcoPlugin.Logger.LogDebug(
            $"Hashed {processedFiles.Count} files in {watch.Elapsed.TotalMilliseconds}ms");

        return results;
    }

    public static async Task<ModFile> CreateModFile(string file)
    {
        var hash = "";

        if (Directory.Exists(file))
        {
            return new ModFile(hash, true);
        }

        try
        {
            hash = await FileHash.HashFile(file);
        }
        catch (Exception e)
        {
            NarcoPlugin.Logger.LogError($"Error hashing file '{file}': {e.Message}");
            hash = "";
        }

        return new ModFile(hash);
    }

    public static void CompareModFiles(
        string basePath,
        List<SyncPath> syncPaths,
        SyncPathModFiles localModFiles,
        SyncPathModFiles remoteModFiles,
        out SyncPathFileList addedFiles,
        out SyncPathFileList updatedFiles,
        out SyncPathFileList removedFiles,
        out SyncPathFileList createdDirectories,
        UninstallSet? uninstall = null
    )
    {
        addedFiles = GetAddedFiles(syncPaths, localModFiles, remoteModFiles);
        updatedFiles = GetUpdatedFiles(syncPaths, localModFiles, remoteModFiles);
        removedFiles = GetRemovedFiles(syncPaths, localModFiles, remoteModFiles, uninstall);
        createdDirectories = GetCreatedDirectories(basePath, syncPaths, localModFiles, remoteModFiles);
    }

    public static bool IsExcluded(List<Regex> exclusions, string path)
    {
        return exclusions.Any(regex => regex.IsMatch(path.Replace(@"\", "/")));
    }

    /// <summary>What one entry of a removal list did. Only <see cref="Failed"/> is a problem.</summary>
    public enum RemovalOutcome
    {
        Deleted,

        /// <summary>Covered by an exclusion, so it was never ours to delete.</summary>
        Excluded,

        /// <summary>A directory that has been written to since the comparison.</summary>
        NotEmpty,

        /// <summary>Already gone.</summary>
        Missing,

        /// <summary>Resolves outside the install, so it was never the server's to name.</summary>
        Unsafe,

        /// <summary>The delete threw. The caller decides what to do about it.</summary>
        Failed
    }

    /// <summary>
    ///     Delete one entry of a removal list, refusing what the exclusions cover and any directory
    ///     that is no longer empty.
    ///
    ///     A directory only reaches a removal list while empty — the walk lists an empty directory as
    ///     an entry of its own and descends into every other one — so anything inside it now arrived
    ///     after the comparison. A recursive delete took those files with it, which for a staged
    ///     update happens a whole session later.
    ///
    ///     Folders that this leaves empty go too, see <see cref="EmptiedFolders"/>.
    /// </summary>
    public static RemovalOutcome RemoveLocalEntry(string basePath, string file, List<Regex> exclusions)
    {
        if (IsExcluded(exclusions, file))
        {
            return RemovalOutcome.Excluded;
        }

        if (!InstallPath.TryResolve(basePath, file, out string fullPath))
        {
            return RemovalOutcome.Unsafe;
        }

        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
            EmptiedFolders.RemoveAbove(basePath, file);

            return RemovalOutcome.Deleted;
        }

        if (!Directory.Exists(fullPath))
        {
            return RemovalOutcome.Missing;
        }

        if (Directory.EnumerateFileSystemEntries(fullPath).Any())
        {
            return RemovalOutcome.NotEmpty;
        }

        Directory.Delete(fullPath);
        EmptiedFolders.RemoveAbove(basePath, file);

        return RemovalOutcome.Deleted;
    }
}
