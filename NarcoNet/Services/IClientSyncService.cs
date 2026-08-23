using System.Text.RegularExpressions;

using NarcoNet.Utilities;

namespace NarcoNet.Services;

using SyncPathFileList = Dictionary<string, List<string>>;
using SyncPathModFiles = Dictionary<string, Dictionary<string, ModFile>>;

/// <summary>
///     Service interface for handling file synchronization operations
/// </summary>
public interface IClientSyncService
{
    /// <summary>
    ///     When false (the default), removals are ignored for any sync path the server advertised as
    ///     completely empty, since that is a server misconfiguration far more often than a genuine
    ///     request to delete every file under the path.
    /// </summary>
    bool AllowFullPathWipes { get; set; }

    /// <summary>
    ///     The server's exclusions, set by the plugin once it has them. Re-checked at the moment of
    ///     deletion: the comparison already dropped these, but a removal list outlives the comparison
    ///     that produced it.
    /// </summary>
    List<Regex> Exclusions { get; set; }

    /// <summary>
    ///     Analyzes differences between local and remote mod files
    /// </summary>
    void AnalyzeModFiles(
        SyncPathModFiles localModFiles,
        SyncPathModFiles remoteModFiles,
        List<SyncPath> enabledSyncPaths,
        out SyncPathFileList addedFiles,
        out SyncPathFileList updatedFiles,
        out SyncPathFileList removedFiles,
        out SyncPathFileList createdDirectories,
        Sync.UninstallSet? uninstall = null);

    /// <summary>
    ///     Downloads and synchronizes modified files.
    ///
    ///     <paramref name="remoteModFiles"/> is what the server advertised, so a finished download
    ///     can be checked against the hash it was offered under before it is put in place.
    /// </summary>
    Task SyncModsAsync(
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
        CancellationToken cancellationToken);

    /// <summary>
    ///     Gets the total count of updates across all sync paths
    /// </summary>
    int GetUpdateCount(
        SyncPathFileList addedFiles,
        SyncPathFileList updatedFiles,
        SyncPathFileList removedFiles,
        SyncPathFileList createdDirectories,
        List<SyncPath> enabledSyncPaths,
        bool deleteRemovedFiles);

    /// <summary>
    ///     Checks if update should run in silent mode
    /// </summary>
    bool IsSilentMode(
        SyncPathFileList addedFiles,
        SyncPathFileList updatedFiles,
        SyncPathFileList removedFiles,
        SyncPathFileList createdDirectories,
        List<SyncPath> enabledSyncPaths,
        bool deleteRemovedFiles,
        bool isHeadless);

    /// <summary>
    ///     Checks if restart is required after updates
    /// </summary>
    bool IsRestartRequired(
        SyncPathFileList addedFiles,
        SyncPathFileList updatedFiles,
        SyncPathFileList removedFiles,
        SyncPathFileList createdDirectories,
        List<SyncPath> enabledSyncPaths,
        bool deleteRemovedFiles);

}
