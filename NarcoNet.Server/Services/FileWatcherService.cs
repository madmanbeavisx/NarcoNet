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

        // Every path handed here is one the config layer decided to serve, so every one of them is
        // watched. Filtering on Enabled again here meant an enforced-but-not-default path was served
        // and never watched, so a change to it was invisible until the server restarted.
        List<string> unwatched = [];

        foreach (SyncPath syncPath in syncPaths)
        {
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
                        unwatched.Add(syncPath.Path);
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
                    // Nothing there yet. A sync path created later is never picked up, because
                    // this runs once at startup — the cache's own expiry is what covers it.
                    unwatched.Add(syncPath.Path);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create file watcher for '{Path}'", syncPath.Path);
                unwatched.Add(syncPath.Path);
            }
        }

        _logger.LogInformation(
            "NarcoNet: watching {Watched} of {Total} sync path(s) for changes. Hashes are recomputed within " +
            "{MaxAge:F0}s of a change either way, so a change is never missed outright — only noticed later.",
            _watchers.Count, syncPaths.Count, _syncService.MaxCacheAge.TotalSeconds);

        if (unwatched.Count > 0)
        {
            // Named rather than counted: on a Docker bind mount from a Windows or macOS host the
            // watchers are created and then simply never fire, and an admin wondering why a change
            // took a minute to appear needs to be able to tell the two situations apart.
            _logger.LogWarning(
                "NarcoNet: no watcher for {Count} sync path(s), because nothing is there yet: {Paths}. " +
                "Changes under them are picked up when the hash cache expires rather than immediately.",
                unwatched.Count, string.Join(", ", unwatched));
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
        // A directory has no content hash of its own: creating, deleting, or renaming one raises
        // Created/Deleted/Renamed, and any change to a file inside raises its own event. On Windows,
        // NTFS also emits Changed on a directory when its write time flushes (e.g., when a child
        // folder such as data/ is created or when a directory is first walked), which would
        // spuriously invalidate a freshly computed cache.
        if (IsOwnDiagnostics(e.FullPath)
            || (e.ChangeType == WatcherChangeTypes.Changed && Directory.Exists(e.FullPath)))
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
