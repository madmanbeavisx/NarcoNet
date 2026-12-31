using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

using Microsoft.Extensions.Logging;

using NarcoNet.Server.Models;
using NarcoNet.Server.Utilities;
using NarcoNet.Utilities;

using SPTarkov.DI.Annotations;

namespace NarcoNet.Server.Services;

/// <summary>
///     Service for handling file synchronization operations
/// </summary>
// Singleton: this holds the hash cache and it must be the SAME instance everywhere. [Injectable]
// alone means Transient, so the file watcher, the HTTP listener and the mod entry point each got
// their own — the watcher then invalidated a cache nobody read, and clients were served stale
// hashes until the server restarted.
[Injectable(InjectionType = InjectionType.Singleton)]
public class SyncService
{
    private readonly SemaphoreSlim _limiter = new(1024, 1024);
    private readonly SemaphoreSlim _hashCacheLock = new(1, 1);
    private readonly ILogger<SyncService> _logger;
    private readonly ServerPathService _paths;

    /// <summary>
    ///     Never listed and never served, whatever the config says: NarcoNet's own data folder, with
    ///     the upload key, staged archives and records, and Fika's settings, with its API key.
    /// </summary>
    private readonly PrivateFolder[] _privateFolders;

    /// <summary>
    ///     Hashes cached per profile. Two profiles may share a sync path but exclude different files
    ///     inside it, so a single shared cache would serve one client the other's file list. Each
    ///     entry also records which sync paths it covers: a client asking for a path the cached entry
    ///     was not computed for used to receive nothing for it, which reads downstream as "the server
    ///     deleted everything here".
    /// </summary>
    private readonly Dictionary<string, ProfileHashCache> _hashCache = new();

    /// <summary>
    ///     Where the diagnostic file dump is written. Set to the mod's own folder at startup: the
    ///     server's working directory is part of the installed image in a container deployment and is
    ///     not writable by the user the server drops to, while the mod folder always is — it is where
    ///     config.yaml lives, which is also where an admin looks for it.
    /// </summary>
    internal string? DiagnosticsDirectory { get; set; }

    /// <summary>Set once a dump write fails, so a read-only location is reported once, not per hash.</summary>
    private bool _dumpDisabled;

    /// <summary>
    ///     Refuse to serve anything while two paths differ only in case, rather than serving the
    ///     first by ordinal order and warning. Off by default: one stray file would otherwise stop
    ///     every client syncing every mod.
    /// </summary>
    internal bool StrictPaths { get; set; }

    /// <summary>Collisions already logged, so a warning is not repeated every time the cache expires.</summary>
    private readonly HashSet<string> _announcedCollisions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     How long a cached entry may be served before it is recomputed regardless of whether the
    ///     watcher said anything.
    ///
    ///     The watcher is the fast path, not the guarantee. It cannot see everything: a Docker bind
    ///     mount from a Windows or macOS host does not propagate inotify at all, a large tree can
    ///     exhaust the inotify watch limit, and a sync path created after startup was never watched.
    ///     In any of those cases the cache would otherwise stay warm and wrong until the server was
    ///     restarted, and clients would be told the server holds files it no longer does. A minute
    ///     of staleness is the worst case instead.
    /// </summary>
    internal TimeSpan MaxCacheAge { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The clock, so a test can age an entry without waiting for one.</summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    private sealed record ProfileHashCache(
        HashSet<string> CoveredPaths,
        Dictionary<string, Dictionary<string, ModFile>> Result,
        DateTime ComputedAt);

    /// <summary>Past its age, an entry is treated as if it were not there at all.</summary>
    private bool IsStale(ProfileHashCache entry) => UtcNow() - entry.ComputedAt >= MaxCacheAge;

    public SyncService(ILogger<SyncService> logger, ServerPathService paths)
    {
        _logger = logger;
        _paths = paths;
        _privateFolders =
        [
            new PrivateFolder(Path.Combine(paths.ModFolder, NarcoNetConstants.ServerDataDirectoryName)),
            new PrivateFolder(paths.ResolveFullPath(NarcoNetConstants.FikaServerSettings)),

            // Names the admins and their mods, and a profile ID is all it takes to be served as one.
            .. ConfigService.PrivateFileNames.Select(name => new PrivateFolder(Path.Combine(paths.ModFolder, name))),
        ];
    }

    /// <summary>
    ///     Invalidate the hash cache so the next request recomputes fresh hashes.
    ///     Called by FileWatcherService when files change on disk.
    /// </summary>
    public void InvalidateHashCache()
    {
        lock (_hashCache)
        {
            _hashCache.Clear();
        }

        _logger.LogDebug("Hash cache invalidated");
    }

    /// <summary>
    ///     Get all files in a directory recursively, respecting exclusions.
    ///     A sync path may also target a single file, in which case that file is returned as-is —
    ///     this is how mods with assemblies outside BepInEx (e.g. EscapeFromTarkov_Data/Managed)
    ///     are synced without exposing the whole directory. Matches the client (Sync.GetFilesInDirectory).
    ///
    ///     <see cref="IsListedUnder"/> answers the same question for one path, and must follow any
    ///     change to the rules here.
    /// </summary>
    internal async Task<List<string>> GetFilesInDirectoryAsync(string baseDir, string dir, List<Regex> exclusions)
    {
        if (_privateFolders.Any(folder => folder.Contains(dir)))
        {
            return [];
        }

        return await WalkAsync(baseDir, dir, exclusions);
    }

    private async Task<List<string>> WalkAsync(string baseDir, string dir, List<Regex> exclusions)
    {
        // Single-file target — must be checked before the directory guard, which would
        // otherwise reject every file path before we get here.
        if (File.Exists(dir))
        {
            return [dir];
        }

        if (!Directory.Exists(dir))
        {
            _logger.LogWarning("Sync path '{Dir}' does not exist", dir);
            return [];
        }

        List<string> files =
        [
        ];
        DirectoryInfo dirInfo = new(dir);

        // Get files in current directory
        foreach (FileInfo file in dirInfo.GetFiles())
        {
            string filePath = file.FullName;
            if (IsWithheld(file, exclusions, baseDir))
            {
                continue;
            }

            files.Add(filePath);
        }

        // Get subdirectories
        foreach (DirectoryInfo subDir in dirInfo.GetDirectories())
        {
            string subDirPath = subDir.FullName;
            if (IsWithheld(subDir, exclusions, baseDir))
            {
                continue;
            }

            List<string> subFiles = await WalkAsync(baseDir, subDirPath, exclusions);
            if (subFiles.Count > 0)
            {
                files.AddRange(subFiles);
                continue;
            }

            // An empty directory is an entry of its own, so clients do not treat it as removed. Only
            // a genuinely empty one: a directory that emptied because everything in it is excluded
            // is not something to advertise, or clients create the folder the admin excluded — and
            // create it again every time it is deleted. Both clients list empty directories on this
            // rule too, so the walks agree.
            if (!Directory.EnumerateFileSystemEntries(subDirPath).Any())
            {
                files.Add(subDirPath);
            }
        }

        return files;
    }

    /// <summary>Whether the walk leaves an entry of a directory out, and everything under it with it.</summary>
    private bool IsWithheld(FileSystemInfo entry, List<Regex> exclusions, string baseDir) =>
        IsExcluded(entry.FullName, exclusions, baseDir) || _privateFolders.Any(folder => folder.ContainsEntry(entry));

    /// <summary>
    ///     Check if a path is excluded based on exclusion patterns.
    ///
    ///     Matches in <em>on-disk</em> space: the walk produces disk paths, and the patterns were
    ///     converted from canonical once at config load (see <see cref="ResolvedProfile.ToDiskPath"/>).
    ///     Converting here instead would run per file and per directory.
    /// </summary>
    private bool IsExcluded(string path, List<Regex> compiledExclusions, string? baseDir = null)
    {
        // Convert absolute path to relative path from server root for pattern matching
        string relativePath;
        if (baseDir != null && Path.IsPathFullyQualified(path))
        {
            relativePath = Path.GetRelativePath(baseDir, path);
        }
        else
        {
            relativePath = path;
        }

        string unixPath = PathHelper.ToUnixPath(relativePath);
        return compiledExclusions.Any(regex => regex.IsMatch(unixPath));
    }

    /// <summary>
    ///     Build a ModFile object for a given file path.
    ///
    ///     A file that cannot be read comes back with an empty hash, the contract's "the server could
    ///     not read this file". Clients leave those alone, and the rest of the listing is served.
    /// </summary>
    private async Task<ModFile> BuildModFileAsync(string file, CancellationToken cancellationToken = default)
    {
        FileInfo fileInfo = new(file);
        if (fileInfo.Attributes.HasFlag(FileAttributes.Directory))
        {
            return new ModFile("", true);
        }

        var retryCount = 0;
        while (true)
        {
            try
            {
                await _limiter.WaitAsync(cancellationToken);
                try
                {
                    string hash = await FileHash.HashFile(file);
                    return new ModFile(hash);
                }
                finally
                {
                    _limiter.Release();
                }
            }
            catch (IOException) when (retryCount < 5)
            {
                _logger.LogDebug("File '{File}' is locked, retrying... (Attempt {RetryCount}/5)", file, retryCount);
                await Task.Delay(500, cancellationToken);
                retryCount++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex,
                    "NarcoNet: cannot read '{File}', so it is advertised without a hash and clients leave "
                    + "their copy alone. Exclude it if the mod holds it open by design.", file);

                return new ModFile(string.Empty);
            }
        }
    }

    /// <summary>
    ///     Hash all files in the configured sync paths
    /// </summary>
    public async Task<Dictionary<string, Dictionary<string, ModFile>>> HashModFilesAsync(
        List<SyncPath> syncPaths,
        ResolvedProfile profile,
        CancellationToken cancellationToken = default)
    {
        string cacheKey = profile.CacheKey;
        var requested = syncPaths.Select(sp => PathHelper.ToUnixPath(sp.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (TryTakeFromCache(cacheKey, requested, out Dictionary<string, Dictionary<string, ModFile>>? cached))
        {
            _logger.LogDebug("Returning cached hashes for profile '{Profile}' ({Count} paths)", cacheKey, cached!.Count);
            return cached;
        }

        // Only one hash computation at a time; concurrent waiters share the result
        await _hashCacheLock.WaitAsync(cancellationToken);
        try
        {
            // Another waiter may have computed a covering entry while we queued
            if (TryTakeFromCache(cacheKey, requested, out cached))
            {
                return cached!;
            }

            // Compute the union of what is already cached and what was asked for, so a client with a
            // different set of enabled paths extends the entry instead of invalidating it.
            HashSet<string> covered = requested;

            // Only ever as far as this profile actually serves. An out-of-date client is handed a
            // profile carrying the self-update path alone, on the same cache key; taking coverage
            // from a fuller entry would record paths this computation never walked, and the next
            // client to ask for them would be told they hold nothing at all.
            HashSet<string> servable =
                [.. profile.SyncPaths.Select(syncPath => PathHelper.ToUnixPath(syncPath.Path))];

            lock (_hashCache)
            {
                // A stale entry is not extended, only replaced: carrying its coverage forward would
                // mean recomputing paths nobody asked for just because an expired entry mentioned
                // them.
                if (_hashCache.TryGetValue(cacheKey, out ProfileHashCache? existing) && !IsStale(existing))
                {
                    covered = [.. requested, .. existing.CoveredPaths];
                    covered.IntersectWith(servable);
                }
            }

            Dictionary<string, Dictionary<string, ModFile>> result = await ComputeHashesAsync(
                profile,
                sp => covered.Contains(PathHelper.ToUnixPath(sp.Path)),
                cancellationToken);

            lock (_hashCache)
            {
                _hashCache[cacheKey] = new ProfileHashCache(covered, result, UtcNow());
            }

            WriteHashDump(cacheKey, result, profile.Exclusions);

            return Filter(result, requested);
        }
        finally
        {
            _hashCacheLock.Release();
        }
    }

    /// <summary>
    ///     Serve from cache only when the cached entry actually covers every requested sync path.
    ///     A partially covering entry used to be filtered down silently, so a client asking for a path
    ///     the entry was never computed for received an empty set for it — indistinguishable, further
    ///     down, from "the server deleted everything under that path".
    /// </summary>
    private bool TryTakeFromCache(
        string cacheKey, HashSet<string> requested, out Dictionary<string, Dictionary<string, ModFile>>? result)
    {
        lock (_hashCache)
        {
            if (_hashCache.TryGetValue(cacheKey, out ProfileHashCache? entry)
                && !IsStale(entry)
                && requested.IsSubsetOf(entry.CoveredPaths))
            {
                result = Filter(entry.Result, requested);
                return true;
            }
        }

        result = null;
        return false;
    }

    private static Dictionary<string, Dictionary<string, ModFile>> Filter(
        Dictionary<string, Dictionary<string, ModFile>> source, HashSet<string> requested)
    {
        Dictionary<string, Dictionary<string, ModFile>> filtered = new();
        foreach ((string key, Dictionary<string, ModFile> files) in source)
        {
            if (requested.Contains(key))
            {
                filtered[key] = files;
            }
        }

        return filtered;
    }

    /// <summary>
    ///     Walk every sync path, hash and return only the active ones.
    ///
    ///     The distinction matters because of ownership. A file is attributed to the first — and so,
    ///     given the longest-first ordering, the most specific — sync path that claims it. Skipping
    ///     an inactive path entirely would leave its files unclaimed, and the catch-all above it
    ///     would pick them up and serve them to everyone. That is precisely what an opt-in path must
    ///     not do: the whole point is that its files reach nobody until they are asked for.
    ///
    ///     So an inactive path is walked and claims its files, and is then neither hashed nor
    ///     returned. Walking is cheap; hashing is the expensive half and is skipped.
    /// </summary>
    private async Task<Dictionary<string, Dictionary<string, ModFile>>> ComputeHashesAsync(
        ResolvedProfile profile,
        Func<SyncPath, bool> isActive,
        CancellationToken cancellationToken)
    {
        Dictionary<string, Dictionary<string, ModFile>> result = new();

        // Folded path -> the spelling that claimed it. Case-insensitive and shared across every sync
        // path, so a file a more specific path already claimed is not served twice and a collision is
        // caught wherever it falls.
        Dictionary<string, string> claimed = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, CaseCollision> collisions = new(StringComparer.OrdinalIgnoreCase);
        DateTime startTime = DateTime.UtcNow;

        string baseDir = _paths.GameRoot;
#if NARCONET_DEBUG_LOGGING
        _logger.LogDebug($"ComputeHashesAsync: Starting to hash files in {profile.SyncPaths.Count} sync paths");
#endif

        foreach (SyncPath syncPath in profile.SyncPaths)
        {
            // A retired path is advertised precisely so it can be empty — that empty listing is the
            // instruction to uninstall. Walking it would log "does not exist" for something whose
            // absence is the point, and there is nothing there to find.
            if (syncPath.Retired)
            {
                if (isActive(syncPath))
                {
                    result[PathHelper.ToUnixPath(syncPath.Path)] = [];
                }

                continue;
            }

            string fullPath = _paths.ResolveFullPath(syncPath.Path);
            List<string> files = await GetFilesInDirectoryAsync(baseDir, fullPath, profile.CompiledExclusions);

            // Afterwards rather than in the walk: a folder of another group can hold a file of this
            // client's, so the folder cannot be skipped as a whole the way an excluded one is.
            files.RemoveAll(file => profile.IsWithheld(ToWirePath(file)));
#if NARCONET_DEBUG_LOGGING
            _logger.LogDebug($"  {syncPath.Path}: Found {files.Count} files");
#endif
            bool active = isActive(syncPath);

            List<(string Disk, string Unix)> mine = Claim(files, baseDir, syncPath, active, claimed, collisions);

            // An inactive path still claims, so an enclosing catch-all does not serve its files. It
            // has nothing to hash, and a collision under it reaches no client, so neither happens.
            if (!active)
            {
                continue;
            }

            ConcurrentDictionary<string, ModFile> filesResult = new();

            // Process files in parallel
            await Parallel.ForEachAsync(mine, cancellationToken, async (candidate, ct) =>
            {
                filesResult[candidate.Unix] = profile.Mark(candidate.Unix, await BuildModFileAsync(candidate.Disk, ct));
            });

            // Use the original syncPath.Path as dictionary key to match client expectations
            result[PathHelper.ToUnixPath(syncPath.Path)] = new Dictionary<string, ModFile>(filesResult);
        }

        ReportCollisions(collisions.Values);

        double elapsed = (DateTime.UtcNow - startTime).TotalMilliseconds;
        _logger.LogDebug("Hashed {Count} files in {Elapsed:F0}ms", claimed.Count, elapsed);

        return result;
    }

    /// <summary>
    ///     Two files whose gameroot-relative paths differ only in case. Only a case-sensitive server
    ///     filesystem can hold them, and no client can: Windows will not keep both in one directory,
    ///     and the client folds every path it handles regardless of its own OS.
    /// </summary>
    private sealed record CaseCollision(string SyncPath, string Winner)
    {
        public List<string> Ignored { get; } = [];
    }

    /// <summary>
    ///     Work out which files this sync path actually serves, and record any that differ from an
    ///     already-claimed file only in case.
    ///
    ///     Canonical paths are resolved here rather than inside the parallel hash: sorting them
    ///     ordinally is both the tie-break between colliding spellings and what keeps the claim
    ///     order independent of the order the directory walk happened to return.
    /// </summary>
    private List<(string Disk, string Unix)> Claim(
        List<string> files,
        string baseDir,
        SyncPath syncPath,
        bool active,
        Dictionary<string, string> claimed,
        Dictionary<string, CaseCollision> collisions)
    {
        // Absolute -> gameroot-relative, then on-disk -> canonical. This is the wire edge: everything
        // downstream is the spelling clients receive, which is why an aliased server directory
        // ('spt') is served as 'SPT_Runtime'.
        List<(string Disk, string Unix)> candidates = files
            .Select(file => (Disk: file, Unix: ToWirePath(file)))
            .OrderBy(candidate => candidate.Unix, StringComparer.Ordinal)
            .ToList();

        List<(string Disk, string Unix)> mine = [];

        foreach ((string disk, string unix) in candidates)
        {
            if (claimed.TryGetValue(unix, out string? owner))
            {
                // Same spelling means an enclosing sync path already served it, which is ordinary.
                // A different one means two files on disk that the client will see as one.
                if (active && !owner.Equals(unix, StringComparison.Ordinal))
                {
                    if (!collisions.TryGetValue(owner, out CaseCollision? collision))
                    {
                        collision = new CaseCollision(syncPath.Path, owner);
                        collisions[owner] = collision;
                    }

                    collision.Ignored.Add(unix);
                }

                continue;
            }

            claimed[unix] = unix;
            mine.Add((disk, unix));
        }

        return mine;
    }

    /// <summary>
    ///     Name both spellings and which one clients get, so an admin can tell what is being served
    ///     from what is dead weight on the server.
    ///
    ///     Warned about once per collision per run rather than per hash: the cache expires on a timer,
    ///     so repeating it would fill the log with something that has not changed. Under
    ///     <see cref="StrictPaths"/> nothing is served at all — the admin has said they would rather
    ///     have no sync than a partial one.
    /// </summary>
    private void ReportCollisions(ICollection<CaseCollision> collisions)
    {
        if (collisions.Count == 0)
        {
            return;
        }

        if (StrictPaths)
        {
            throw new InvalidOperationException(
                $"NarcoNet: {collisions.Count} path(s) on this server differ only in case, and "
                + "strictPaths is on, so nothing is served. "
                + string.Join(" ", collisions.Select(Describe))
                + " Remove or rename the ignored copies, or set strictPaths: false to serve the "
                + "first of each by ordinal order.");
        }

        foreach (CaseCollision collision in collisions)
        {
            if (!_announcedCollisions.Add(collision.Winner))
            {
                continue;
            }

            _logger.LogWarning(
                "NarcoNet: {Detail} No client can hold both — Windows will not keep them in one "
                + "directory, and NarcoNet compares paths case-insensitively everywhere. Serving it "
                + "under sync path '{SyncPath}'; the ignored copies reach no client and can be "
                + "removed from the server. Set strictPaths: true to refuse to sync instead.",
                Describe(collision),
                collision.SyncPath);
        }
    }

    private static string Describe(CaseCollision collision) =>
        $"'{collision.Winner}' is served, and differs only in case from "
        + string.Join(", ", collision.Ignored.Select(path => $"'{path}'"))
        + ".";

    /// <summary>
    ///     Write a diagnostic dump of all hashed files to NarcoNet_KnownFiles.txt
    /// </summary>
    private void WriteHashDump(string profileKey, Dictionary<string, Dictionary<string, ModFile>> hashes, List<string> exclusions)
    {
        if (_dumpDisabled)
        {
            return;
        }

        try
        {
            string gameRoot = _paths.GameRoot;
            string suffix = profileKey == "(base)" ? "" : $"_{profileKey}";
            string dumpDirectory = DiagnosticsDirectory ?? Directory.GetCurrentDirectory();
            bool created = !Directory.Exists(dumpDirectory);
            Directory.CreateDirectory(dumpDirectory);
            if (created)
            {
                CreatedFileAccess.Apply(dumpDirectory, _logger, isDirectory: true);
            }
            string dumpPath = Path.Combine(dumpDirectory, $"NarcoNet_KnownFiles{suffix}.txt");
            var sb = new StringBuilder();
            sb.AppendLine($"# NarcoNet Server — Known Files Dump");
            sb.AppendLine($"# Generated: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
            sb.AppendLine($"# Game Root: {gameRoot}");
            sb.AppendLine($"# Profile: {profileKey}");
            sb.AppendLine($"#");
            sb.AppendLine($"# Exclusions ({exclusions.Count}):");
            foreach (string ex in exclusions)
                sb.AppendLine($"#   {ex}");
            sb.AppendLine($"#");
            sb.AppendLine($"# Format: [SyncPath] | [RelativePath] | [Hash] | [Type]");
            sb.AppendLine($"# ─────────────────────────────────────────────────────────");

            int totalFiles = 0;
            foreach (var (syncPathKey, files) in hashes)
            {
                sb.AppendLine($"#");
                sb.AppendLine($"# SyncPath: {syncPathKey} ({files.Count} entries)");
                sb.AppendLine($"#");

                foreach (var (filePath, modFile) in files.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase))
                {
                    string type = modFile.Directory ? "DIR" : "FILE";
                    string hash = modFile.Directory ? "--" : modFile.Hash;
                    sb.AppendLine($"{syncPathKey} | {filePath} | {hash} | {type}");
                    totalFiles++;
                }
            }

            sb.AppendLine($"#");
            sb.AppendLine($"# Total: {totalFiles} entries across {hashes.Count} sync paths");

            File.WriteAllText(dumpPath, sb.ToString());
            CreatedFileAccess.Apply(dumpPath, _logger);
            _logger.LogInformation("Wrote known files dump to {Path} ({Count} entries)", dumpPath, totalFiles);
        }
        catch (Exception ex)
        {
            // Purely a diagnostic aid, so a location we cannot write to must not turn into a stack
            // trace on every hash computation. Say it once, clearly, and stop trying.
            _dumpDisabled = true;
            _logger.LogWarning(
                "NarcoNet: could not write the known-files diagnostic dump to '{Directory}' ({Reason}). " +
                "Syncing is unaffected; the dump is disabled for this session.",
                DiagnosticsDirectory ?? Directory.GetCurrentDirectory(), ex.Message);
        }
    }

    /// <summary>
    ///     The file on disk a download names, or null when there is no such file.
    ///
    ///     Nobody signs in to ask, so leaving a file off the listing does not withhold it. Only what
    ///     the walk could list for this profile is served; anything else is refused.
    ///
    ///     A path that is off by default is still served. It is advertised so that a player can
    ///     switch it on, and the server is not told who has.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">This profile may not have the file.</exception>
    public string? ResolveDownload(string file, ResolvedProfile profile)
    {
        string fullPath = SanitizeDownloadPath(file, profile.SyncPaths);

        if (!File.Exists(fullPath))
        {
            return null;
        }

        if (_privateFolders.Any(folder => folder.Contains(fullPath))
            || !profile.SyncPaths.Any(syncPath => IsListedUnder(syncPath, fullPath, profile)))
        {
            throw new UnauthorizedAccessException("This server does not share that file");
        }

        return fullPath;
    }

    /// <summary>
    ///     Whether walking <paramref name="syncPath"/> would come across this file: the rules of
    ///     <see cref="GetFilesInDirectoryAsync"/> applied to each step from the sync path down.
    ///
    ///     Each step is looked up in its directory rather than taken from the request. Windows opens
    ///     one file under several names — a short name like 'NARCON~1', a '::$DATA' suffix — and an
    ///     exclusion matches only the name the walk sees.
    /// </summary>
    private bool IsListedUnder(SyncPath syncPath, string fullPath, ResolvedProfile profile)
    {
        if (syncPath.Retired)
        {
            return false;
        }

        string root = _paths.ResolveFullPath(syncPath.Path);
        string relative = Path.GetRelativePath(root, fullPath);

        // A file the config names is listed whatever the exclusions say.
        if (relative == ".")
        {
            return !profile.IsWithheld(ToWirePath(root));
        }

        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            return false;
        }

        var directory = new DirectoryInfo(root);
        FileSystemInfo? entry = null;

        foreach (string name in relative.Split(Path.DirectorySeparatorChar))
        {
            entry = FindEntry(entry as DirectoryInfo ?? directory, name);

            if (entry is null || IsWithheld(entry, profile.CompiledExclusions, _paths.GameRoot))
            {
                return false;
            }
        }

        return entry is FileInfo && !profile.IsWithheld(ToWirePath(entry.FullName));
    }

    /// <summary>The path clients know a file by.</summary>
    private string ToWirePath(string fullPath) => _paths.ToCanonical(Path.GetRelativePath(_paths.GameRoot, fullPath));

    /// <summary>
    ///     The entry with this name. The caller knows the path opens, so when no spelling matches
    ///     exactly the filesystem is one that ignores case.
    /// </summary>
    private static FileSystemInfo? FindEntry(DirectoryInfo directory, string name)
    {
        List<FileSystemInfo> matches =
        [
            .. directory.EnumerateFileSystemInfos()
                .Where(entry => entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase)),
        ];

        return matches.Find(entry => entry.Name.Equals(name, StringComparison.Ordinal)) ?? matches.FirstOrDefault();
    }

    /// <summary>
    ///     Sanitize a download path to ensure it's within allowed sync paths. Containment only: what
    ///     may be served is <see cref="ResolveDownload"/>'s to decide.
    /// </summary>
    public string SanitizeDownloadPath(string file, List<SyncPath> syncPaths)
    {
        // One spelling only. The on-disk server directory name is not rewritten by ToDisk, so it
        // would resolve inside a sync path root and pass containment — addressing one file under two
        // names. Reject before mapping; when not aliased this is never true.
        if (_paths.IsDiskSpelling(file))
        {
            throw new UnauthorizedAccessException(
                $"Path must be spelled with '{ServerDirAlias.CanonicalServerDir}', not the server's on-disk directory name");
        }

        // Map, then resolve, then contain. Resolving first is what makes '..' traversal detectable.
        string normalized = _paths.ResolveFullPath(file);

        foreach (SyncPath syncPath in syncPaths)
        {
            string fullPath = _paths.ResolveFullPath(syncPath.Path);

            // Check if the normalized file path is within the sync path
            // GetRelativePath returns a path without ".." if the file is within the base
            string relativePath = Path.GetRelativePath(fullPath, normalized);
            if (!relativePath.StartsWith("..") && !Path.IsPathRooted(relativePath))
            {
                return normalized;
            }
        }

        throw new UnauthorizedAccessException("Path must match one of the configured sync paths");
    }

}
