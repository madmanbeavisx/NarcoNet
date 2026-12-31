using System.Text.RegularExpressions;

using BepInEx.Logging;
using NarcoNet.Utilities;

namespace NarcoNet.Services;

using SyncPathFileList = Dictionary<string, List<string>>;
using SyncPathModFiles = Dictionary<string, Dictionary<string, ModFile>>;

/// <summary>
///     Handles file synchronization operations for the client
/// </summary>
public class ClientSyncService(ManualLogSource logger, ServerModule serverModule) : IClientSyncService
{
    /// <summary>
    ///     Set by the plugin from the "Allow Full Path Wipes" config entry. Off by default: a server
    ///     that advertises nothing for a sync path is almost always misconfigured, and obeying it
    ///     would delete every local file under that path.
    /// </summary>
    public bool AllowFullPathWipes { get; set; }

    /// <inheritdoc/>
    public List<Regex> Exclusions { get; set; } = [];

    /// <summary>
    ///     Delete one entry of a removal list, saying in the log what happened to it. A refusal is
    ///     not an error: it is the file staying where it is.
    /// </summary>
    private void Remove(string file, string suffix)
    {
        try
        {
            switch (Sync.RemoveLocalEntry(Directory.GetCurrentDirectory(), file, Exclusions))
            {
                case Sync.RemovalOutcome.Deleted:
                    logger.LogInfo($"Deleted{suffix}: {file}");
                    break;

                case Sync.RemovalOutcome.Excluded:
                    logger.LogInfo($"Left '{file}' alone: it is excluded.");
                    break;

                case Sync.RemovalOutcome.NotEmpty:
                    logger.LogInfo(
                        $"Left '{file}' alone: it was empty when the file lists were compared and something has " +
                        "written to it since.");
                    break;

                case Sync.RemovalOutcome.Unsafe:
                    logger.LogError(InstallPath.RefusalMessage(file, Directory.GetCurrentDirectory()));
                    break;
            }
        }
        catch (Exception e)
        {
            logger.LogError($"Failed to delete '{file}': {e.Message}");
        }
    }

    /// <summary>
    ///     The hash the server offered this file under, or empty when it did not offer one.
    ///
    ///     Empty is not a failure: the contract says an empty hash means the server could not read
    ///     the file, and treating that as a mismatch would make it impossible to download for good.
    /// </summary>
    private static string ExpectedHash(SyncPathModFiles remoteModFiles, string syncPath, string file)
    {
        if (!remoteModFiles.TryGetValue(syncPath, out Dictionary<string, ModFile>? files))
        {
            return string.Empty;
        }

        return files.TryGetValue(file, out ModFile? modFile) ? modFile.Hash : string.Empty;
    }

    /// <summary>
    ///     Drop removals for sync paths the server advertised as completely empty, so a server-side
    ///     misconfiguration cannot wipe the client. See <see cref="Sync.FindFullWipes"/>.
    /// </summary>
    private void GuardAgainstFullWipes(
        List<SyncPath> enabledSyncPaths,
        SyncPathModFiles localModFiles,
        SyncPathModFiles remoteModFiles,
        SyncPathFileList removedFiles,
        Sync.UninstallSet? uninstall)
    {
        Dictionary<string, int> wipes =
            Sync.FindFullWipes(enabledSyncPaths, localModFiles, remoteModFiles, removedFiles, uninstall);
        if (wipes.Count == 0)
        {
            return;
        }

        foreach (KeyValuePair<string, int> wipe in wipes)
        {
            if (AllowFullPathWipes)
            {
                logger.LogWarning(
                    $"NarcoNet: the server lists no files at all under '{wipe.Key}', which would delete all " +
                    $"{wipe.Value} local file(s) there. Proceeding because 'Allow Full Path Wipes' is enabled.");
                continue;
            }

            logger.LogError(
                $"NarcoNet: REFUSING TO DELETE {wipe.Value} file(s) under '{wipe.Key}'. The server lists no " +
                "files at all for this sync path, which normally means the path is missing or misconfigured " +
                "on the server rather than that every file was deleted. Nothing under this path will be " +
                "removed. Ask your server admin to check the path, or set 'Allow Full Path Wipes' in the " +
                "NarcoNet config if the deletion really is intended.");

            removedFiles[wipe.Key] = [];
        }
    }

    /// <inheritdoc/>
    public void AnalyzeModFiles(
        SyncPathModFiles localModFiles,
        SyncPathModFiles remoteModFiles,
        List<SyncPath> enabledSyncPaths,
        out SyncPathFileList addedFiles,
        out SyncPathFileList updatedFiles,
        out SyncPathFileList removedFiles,
        out SyncPathFileList createdDirectories,
        Sync.UninstallSet? uninstall = null)
    {
#if NARCONET_DEBUG_LOGGING
        logger.LogDebug($"AnalyzeModFiles: Comparing {localModFiles.Count} local sync paths with {remoteModFiles.Count} remote sync paths");
#endif
        Sync.CompareModFiles(
            Directory.GetCurrentDirectory(),
            enabledSyncPaths,
            localModFiles,
            remoteModFiles,
            out addedFiles,
            out updatedFiles,
            out removedFiles,
            out createdDirectories,
            uninstall
        );

        GuardAgainstFullWipes(enabledSyncPaths, localModFiles, remoteModFiles, removedFiles, uninstall);

        int addedCount = addedFiles.SelectMany(path => path.Value).Count();
        int updatedCount = updatedFiles.SelectMany(path => path.Value).Count();
        int removedCount = removedFiles.SelectMany(path => path.Value).Count();

        logger.LogDebug($"File changes detected: {addedCount} added, {updatedCount} updated, {removedCount} removed");

        LogFileChanges("Added", addedFiles);
        LogFileChanges("Updated", updatedFiles);
        LogFileChanges("Removed", removedFiles);
    }

    /// <inheritdoc/>
    public async Task SyncModsAsync(
        SyncPathFileList filesToAdd,
        SyncPathFileList filesToUpdate,
        SyncPathFileList directoriesToCreate,
        SyncPathFileList filesToRemove,
        SyncPathModFiles remoteModFiles,
        List<SyncPath> enabledSyncPaths,
        bool deleteRemovedFiles,
        string pendingUpdatesDir,
        IProgress<(int current, int total)> progress,
        IProgress<(long current, long total)> byteProgress,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(pendingUpdatesDir))
        {
            Directory.CreateDirectory(pendingUpdatesDir);
#if NARCONET_DEBUG_LOGGING
            logger.LogDebug($"Created pending updates directory: {pendingUpdatesDir}");
#endif
        }

#if NARCONET_DEBUG_LOGGING
        logger.LogDebug($"SyncModsAsync: Processing {filesToAdd.Sum(x => x.Value.Count)} additions, {filesToUpdate.Sum(x => x.Value.Count)} updates, {filesToRemove.Sum(x => x.Value.Count)} removals");
#endif

        // Delete removed files first (only for non-restart-required paths)
        if (deleteRemovedFiles)
        {
            foreach (SyncPath syncPath in enabledSyncPaths.Where(sp => !sp.RestartRequired))
            {
                if (!filesToRemove.TryGetValue(syncPath.Path, out var removeFiles))
                {
                    continue;
                }

                foreach (string file in removeFiles)
                {
                    Remove(file, "");
                }
            }
        }
        // Also delete files for enforced paths when deleteRemovedFiles is off
        foreach (SyncPath syncPath in enabledSyncPaths.Where(sp => sp.Enforced && !sp.RestartRequired && !deleteRemovedFiles))
        {
            if (!filesToRemove.TryGetValue(syncPath.Path, out var removeFiles))
            {
                continue;
            }

            foreach (string file in removeFiles)
            {
                Remove(file, " (enforced)");
            }
        }

        // Create directories for ALL paths (directories are never locked, no restart needed)
        foreach (SyncPath syncPath in enabledSyncPaths)
        {
            if (!directoriesToCreate.TryGetValue(syncPath.Path, out var dirsToCreate))
                continue;

            foreach (string dir in dirsToCreate)
            {
                try
                {
                    if (!InstallPath.TryResolve(Directory.GetCurrentDirectory(), dir, out string fullPath))
                    {
                        logger.LogError(InstallPath.RefusalMessage(dir, Directory.GetCurrentDirectory()));
                        continue;
                    }

                    Directory.CreateDirectory(fullPath);
                    logger.LogInfo($"Created directory: {dir}");
                }
                catch (Exception e)
                {
                    logger.LogError($"Failed to create directory: {e}");
                }
            }

            // Clear handled entries so they don't count toward restart
            if (syncPath.RestartRequired)
                dirsToCreate.Clear();
        }

        // Delete empty directory entries for restart-required paths immediately
        // (empty dirs are never locked — dirs with files are left for the restart path)
        foreach (SyncPath syncPath in enabledSyncPaths.Where(sp => sp.RestartRequired))
        {
            if (!(deleteRemovedFiles || syncPath.Enforced))
                continue;

            if (!filesToRemove.TryGetValue(syncPath.Path, out var removeFiles))
                continue;

            List<string> handledDirs = [];
            foreach (string file in removeFiles)
            {
                if (!InstallPath.TryResolve(Directory.GetCurrentDirectory(), file, out string fullPath))
                {
                    logger.LogError(InstallPath.RefusalMessage(file, Directory.GetCurrentDirectory()));
                    handledDirs.Add(file);
                    continue;
                }

                if (!Directory.Exists(fullPath))
                {
                    continue;
                }

                if (Sync.IsExcluded(Exclusions, file))
                {
                    // Handled in the sense that matters here: nothing is going to happen to it, so
                    // it must not be what asks the player to restart.
                    logger.LogInfo($"Left '{file}' alone: it is excluded.");
                    handledDirs.Add(file);
                    continue;
                }

                if (Directory.EnumerateFileSystemEntries(fullPath).Any())
                {
                    continue;
                }

                try
                {
                    Directory.Delete(fullPath);
                    EmptiedFolders.RemoveAbove(Directory.GetCurrentDirectory(), file);
                    logger.LogInfo($"Deleted empty directory: {file}");
                    handledDirs.Add(file);
                }
                catch (Exception e)
                {
                    logger.LogError($"Failed to delete directory '{file}': {e.Message}");
                }
            }

            // Remove handled directories so they don't count toward restart
            foreach (string dir in handledDirs)
                removeFiles.Remove(dir);
        }

        // Prepare download tasks
        SemaphoreSlim limiter = new(8);
        SyncPathFileList filesToDownload = enabledSyncPaths
            .Select(syncPath => new KeyValuePair<string, List<string>>(
                syncPath.Path,
                [.. filesToAdd[syncPath.Path], .. filesToUpdate[syncPath.Path]]
            ))
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);

        logger.LogDebug($"Downloading files...");
#if NARCONET_DEBUG_LOGGING
        foreach (var kvp in filesToDownload)
        {
            if (kvp.Value.Count > 0)
            {
                logger.LogDebug($"  {kvp.Key}: {kvp.Value.Count} files to download");
            }
        }
#endif

        // Aggregate byte progress counters shared across all concurrent downloads
        long bytesDownloaded = 0;
        long bytesTotal = 0;

        List<Task> downloadTasks = enabledSyncPaths
            .SelectMany(syncPath =>
                filesToDownload.TryGetValue(syncPath.Path, out List<string>? pathFilesToDownload)
                    ? pathFilesToDownload.Select(file =>
                    {
                        // Per-file byte progress that aggregates into the shared counters
                        bool fileSizeRegistered = false;
                        long previousBytes = 0;
                        var fileByteProgress = new Progress<(long bytesDownloaded, long totalBytes)>(p =>
                        {
                            if (!fileSizeRegistered)
                            {
                                fileSizeRegistered = true;
                                Interlocked.Add(ref bytesTotal, p.totalBytes);
                            }
                            long delta = p.bytesDownloaded - previousBytes;
                            previousBytes = p.bytesDownloaded;
                            if (delta > 0)
                            {
                                Interlocked.Add(ref bytesDownloaded, delta);
                            }
                            byteProgress.Report((Interlocked.Read(ref bytesDownloaded), Interlocked.Read(ref bytesTotal)));
                        });

                        string expectedHash = ExpectedHash(remoteModFiles, syncPath.Path, file);

                        if (syncPath.RestartRequired)
                        {
                            // For restart-required files, download to PendingUpdates
                            return serverModule.DownloadFile(
                                file,
                                pendingUpdatesDir,
                                limiter,
                                cancellationToken,
                                fileByteProgress,
                                expectedHash
                            );
                        }

                        // For non-restart files, download directly to game root
                        return serverModule.DownloadFile(
                            file,
                            Directory.GetCurrentDirectory(),
                            limiter,
                            cancellationToken,
                            fileByteProgress,
                            expectedHash
                        );
                    })
                    : []
            )
            .ToList();

        int totalDownloadCount = downloadTasks.Count;
        var downloadCount = 0;

        // Report initial progress so the UI shows the total immediately
        progress.Report((0, totalDownloadCount));

        // Download files with progress reporting
        while (downloadTasks.Count > 0 && !cancellationToken.IsCancellationRequested)
        {
            Task task = await Task.WhenAny(downloadTasks);

            try
            {
                await task;
            }
            catch (Exception e)
            {
                if (e is TaskCanceledException && cancellationToken.IsCancellationRequested)
                {
                    continue;
                }

                logger.LogError($"Download failed: {e.Message}");
                throw;
            }

            downloadTasks.Remove(task);
            downloadCount++;
            progress.Report((downloadCount, totalDownloadCount));
        }

        logger.LogDebug("All files downloaded successfully");
    }

    /// <inheritdoc/>
    public int GetUpdateCount(
        SyncPathFileList addedFiles,
        SyncPathFileList updatedFiles,
        SyncPathFileList removedFiles,
        SyncPathFileList createdDirectories,
        List<SyncPath> enabledSyncPaths,
        bool deleteRemovedFiles)
    {
        return enabledSyncPaths
            .Select(syncPath =>
                addedFiles[syncPath.Path].Count
                + updatedFiles[syncPath.Path].Count
                + (deleteRemovedFiles || syncPath.Enforced ? removedFiles[syncPath.Path].Count : 0)
                + createdDirectories[syncPath.Path].Count
            )
            .Sum();
    }

    /// <inheritdoc/>
    public bool IsSilentMode(
        SyncPathFileList addedFiles,
        SyncPathFileList updatedFiles,
        SyncPathFileList removedFiles,
        SyncPathFileList createdDirectories,
        List<SyncPath> enabledSyncPaths,
        bool deleteRemovedFiles,
        bool isHeadless)
    {
        if (isHeadless)
        {
            return true;
        }

        return enabledSyncPaths.All(syncPath =>
            syncPath.Silent
            || addedFiles[syncPath.Path].Count == 0
            && updatedFiles[syncPath.Path].Count == 0
            && (!(deleteRemovedFiles || syncPath.Enforced) || removedFiles[syncPath.Path].Count == 0)
            && createdDirectories[syncPath.Path].Count == 0
        );
    }

    /// <inheritdoc/>
    public bool IsRestartRequired(
        SyncPathFileList addedFiles,
        SyncPathFileList updatedFiles,
        SyncPathFileList removedFiles,
        SyncPathFileList createdDirectories,
        List<SyncPath> enabledSyncPaths,
        bool deleteRemovedFiles)
    {
        return !enabledSyncPaths.All(syncPath =>
            !syncPath.RestartRequired
            || addedFiles[syncPath.Path].Count == 0
            && updatedFiles[syncPath.Path].Count == 0
            && (!(deleteRemovedFiles || syncPath.Enforced) || removedFiles[syncPath.Path].Count == 0)
            && createdDirectories[syncPath.Path].Count == 0
        );
    }

    private void LogFileChanges(string changeType, SyncPathFileList changes)
    {
        int totalCount = changes.SelectMany(path => path.Value).Count();
        if (totalCount > 0)
        {
            foreach (KeyValuePair<string, List<string>> syncPath in changes.Where(kvp => kvp.Value.Count > 0))
            {
                logger.LogDebug($"  [{syncPath.Key}]");
                string prefix = changeType switch
                {
                    "Added" => "+",
                    "Updated" => "*",
                    "Removed" => "-",
                    _ => "?"
                };

                foreach (string file in syncPath.Value)
                {
                    logger.LogDebug($"    {prefix} {file}");
                }
            }
        }
    }
}
