using Microsoft.Extensions.Logging;

using NarcoNet.Utilities;

using SPTarkov.DI.Annotations;

namespace NarcoNet.Server.Services;

/// <summary>
///     Watches sync path directories at runtime and invalidates the hash cache
///     when files are added, modified, or deleted — so the next client request
///     recomputes fresh hashes via full comparison.
/// </summary>
// Singleton: owns FileSystemWatcher instances for the process. A second copy would mean duplicate
// watchers and orphaned OS handles.
[Injectable(InjectionType = InjectionType.Singleton)]
public class FileWatcherService : IDisposable
{
    private readonly ILogger<FileWatcherService> _logger;
    private readonly SyncService _syncService;
    private readonly ServerPathService _paths;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Timer _debounceTimer;

    /// <summary>
    ///     Where NarcoNet writes its own diagnostics. Snapshotted when watching starts, which is
    ///     after the server has set it.
    /// </summary>
    private string? _diagnosticsRoot;

    public FileWatcherService(
        ILogger<FileWatcherService> logger,
        SyncService syncService,
        ServerPathService paths)
    {
        _logger = logger;
        _syncService = syncService;
        _paths = paths;
        _debounceTimer = new Timer(OnDebounceElapsed, null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>
    ///     Start watching all enabled sync path directories for file changes
    /// </summary>
    public void StartWatching(List<SyncPath> syncPaths)
    {
        _diagnosticsRoot = NormalizeDirectory(_syncService.DiagnosticsDirectory);

        foreach (SyncPath syncPath in syncPaths)
        {
            if (!syncPath.Enabled)
            {
                continue;
            }

            // Watchers are a filesystem concern, so they watch the on-disk path.
            string fullPath = _paths.ResolveFullPath(syncPath.Path);

            try
            {
                if (File.Exists(fullPath))
                {
                    // Single file: watch parent directory with filename filter
                    string? parentDir = Path.GetDirectoryName(fullPath);
                    string fileName = Path.GetFileName(fullPath);

                    if (parentDir == null || !Directory.Exists(parentDir))
                    {
                        _logger.LogWarning("Parent directory for sync path '{Path}' does not exist, skipping watcher", syncPath.Path);
                        continue;
                    }

                    CreateWatcher(parentDir, fileName, syncPath.Path);
                }
                else if (Directory.Exists(fullPath))
                {
                    CreateWatcher(fullPath, "*", syncPath.Path);
                }
                else
                {
                    _logger.LogWarning("Sync path '{Path}' does not exist, skipping watcher", syncPath.Path);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create file watcher for '{Path}'", syncPath.Path);
            }
        }

        if (_watchers.Count > 0)
        {
            _logger.LogInformation("File watchers started for {Count} sync paths", _watchers.Count);
        }
    }

    private void CreateWatcher(string directory, string filter, string syncPathName)
    {
        var watcher = new FileSystemWatcher(directory, filter)
        {
            IncludeSubdirectories = filter == "*",
            InternalBufferSize = 65536, // 64KB (default 8KB too small for bulk ops)
            NotifyFilter = NotifyFilters.FileName
                           | NotifyFilters.DirectoryName
                           | NotifyFilters.LastWrite
                           | NotifyFilters.Size
                           | NotifyFilters.CreationTime
        };

        watcher.Created += OnFileSystemEvent;
        watcher.Changed += OnFileSystemEvent;
        watcher.Deleted += OnFileSystemEvent;
        watcher.Renamed += OnFileSystemEvent;
        watcher.Error += OnWatcherError;
        watcher.EnableRaisingEvents = true;

        _watchers.Add(watcher);

#if NARCONET_DEBUG_LOGGING
        _logger.LogDebug("File watcher created for '{SyncPath}' (directory: {Dir}, filter: {Filter})",
            syncPathName, directory, filter);
#endif
    }

    private void OnFileSystemEvent(object sender, FileSystemEventArgs e)
    {
        if (IsOwnDiagnostics(e.FullPath))
        {
            return;
        }

        ResetDebounceTimer();
    }

    /// <summary>
    ///     NarcoNet writes its diagnostic dump into the mod's own folder, which is inside
    ///     'SPT_Runtime/user/mods'. On a server syncing that path, every hash computation would
    ///     otherwise invalidate the cache it had just filled a second earlier, leaving the cache
    ///     permanently cold. Exclusions cannot cover this: they are matched during the walk, and a
    ///     watcher event is not a walk.
    /// </summary>
    private bool IsOwnDiagnostics(string fullPath)
    {
        if (_diagnosticsRoot is null)
        {
            return false;
        }

        try
        {
            string full = Path.GetFullPath(fullPath);

            // The folder itself counts: it is created on the first dump, and that creation is a
            // watcher event like any other.
            return full.Equals(_diagnosticsRoot, StringComparison.OrdinalIgnoreCase) ||
                   full.StartsWith(_diagnosticsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Absolute and without a trailing separator, so a sibling 'data-old' cannot match.</summary>
    private static string? NormalizeDirectory(string? directory) =>
        string.IsNullOrWhiteSpace(directory)
            ? null
            : Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        _logger.LogWarning(e.GetException(), "File watcher error (buffer overflow?), scheduling rescan");
        ResetDebounceTimer();
    }

    private void ResetDebounceTimer()
    {
        _debounceTimer.Change(1000, Timeout.Infinite);
    }

    private void OnDebounceElapsed(object? state)
    {
        _syncService.InvalidateHashCache();
        _logger.LogDebug("File change detected, hash cache invalidated");
    }

    public void Dispose()
    {
        _debounceTimer.Dispose();

        foreach (FileSystemWatcher watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }

        _watchers.Clear();
    }
}
