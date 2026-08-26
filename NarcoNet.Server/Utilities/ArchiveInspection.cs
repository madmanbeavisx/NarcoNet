namespace NarcoNet.Server.Utilities;

/// <summary>One file the archive would write, and whether something is already there.</summary>
internal sealed record PlannedFile(string Path, long Size, bool Replaces);

/// <summary>
///     What an archive turned out to be: either a refusal with a reason an admin can act on, or a
///     plan of what it would do.
/// </summary>
internal sealed record ArchivePlan(
    IReadOnlyList<PlannedFile> Files,
    bool RestartRequired,
    IReadOnlyList<string> Roots)
{
    /// <summary>
    ///     Assemblies in here that this SPT would refuse to load. Reported rather than refused: an
    ///     admin staging a mod ahead of an upgrade is doing something reasonable, and the upload
    ///     already asks before it installs anything.
    /// </summary>
    public IReadOnlyList<Incompatible> Incompatible { get; init; } = [];
}

/// <summary>
///     Everything that decides whether an archive is allowed anywhere near the game root, run against
///     the entry listing so that nothing is written before it has passed.
///
///     The caps exist because an archive is a stranger's file: an entry can claim any size, a few
///     kilobytes can decompress to fill a disk, and a path can point anywhere unless it is made not
///     to.
/// </summary>
internal static class ArchiveInspection
{
    /// <summary>Nothing legitimate comes close; a mod is hundreds of files, not tens of thousands.</summary>
    internal const int MaxEntries = 20_000;

    /// <summary>Total unpacked size. A cap on the archive alone does not bound what it becomes.</summary>
    internal const long MaxUnpackedBytes = 16L * 1024 * 1024 * 1024;

    /// <summary>
    ///     Past this, an entry is compressing far better than any real mod file and is likelier to be
    ///     a bomb than a bundle. Only applied above a floor, since tiny files compress absurdly well
    ///     as a matter of course.
    /// </summary>
    internal const long MaxCompressionRatio = 200;

    private const long RatioFloorBytes = 1024 * 1024;

    /// <summary>
    ///     Check every entry and build the plan, or return the first reason to refuse.
    ///
    ///     Cheapest checks first, so a hostile archive is turned away before anything expensive
    ///     happens to it.
    /// </summary>
    /// <summary>
    ///     Whether this server's filesystem tells 'BepInEx' from 'bepinex'.
    ///
    ///     Settable so a test can have either. Windows does not, and on Windows an archive spelling a
    ///     root differently still lands where it should — refusing it there would turn away an upload
    ///     that works.
    /// </summary>
    internal static bool CaseSensitivePaths { get; set; } = !OperatingSystem.IsWindows();

    public static string? Inspect(
        IReadOnlyList<ArchiveEntry> entries,
        string modFolderRelative,
        Func<string, bool> exists,
        out ArchivePlan? plan)
    {
        plan = null;

        if (entries.Count == 0)
        {
            return "the archive is empty.";
        }

        if (entries.Count > MaxEntries)
        {
            return $"the archive holds {entries.Count} entries, past the {MaxEntries} NarcoNet will consider.";
        }

        var files = new List<PlannedFile>();
        var roots = new List<string>();
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        long unpacked = 0;

        foreach (ArchiveEntry entry in entries)
        {
            if (entry.IsSymlink)
            {
                return $"'{entry.Path}' is a symbolic link. An archive that can create links can point "
                       + "one anywhere on the server, so none are accepted.";
            }

            if (!TryNormalize(entry.Path, out string path))
            {
                return $"'{entry.Path}' is not a path this archive may contain — it is absolute, names a "
                       + "drive, or climbs out with '..'.";
            }

            if (entry.IsDirectory || path.Length == 0)
            {
                continue;
            }

            string? root = MisspelledRootOf(path);
            if (root == null)
            {
                return $"'{path}' is outside every folder an upload may write to "
                       + $"({string.Join(", ", UploadRoots.Allowed)}).";
            }

            // Only where the filesystem cares. This server writes the path the archive gives, so here
            // 'bepinex/plugins/Mod.dll' makes a second folder beside 'BepInEx/plugins' that nothing
            // reads — the upload succeeds and the mod is silently absent. On Windows the same archive
            // lands correctly, and refusing it would turn away an upload that works.
            if (CaseSensitivePaths && !path.StartsWith(root + "/", StringComparison.Ordinal))
            {
                return $"'{path}' spells its folder differently from the game: it has to start "
                       + $"'{root}/' exactly. This server's filesystem tells them apart, so it would "
                       + "land in a second folder beside the real one where nothing would read it.";
            }

            if (IsNarcoNetsOwn(path, modFolderRelative))
            {
                return $"'{path}' is inside NarcoNet's own folder. An upload does not get to replace the "
                       + "thing handling it, its config, or its upload key.";
            }

            if (seen.TryGetValue(path, out string? already))
            {
                return already.Equals(path, StringComparison.Ordinal)
                    ? $"'{path}' appears twice in the archive."
                    : $"'{path}' and '{already}' differ only in case. No client can hold both, so the "
                      + "archive has to say which it means.";
            }

            seen[path] = path;

            unpacked += entry.Size;
            if (unpacked > MaxUnpackedBytes)
            {
                return $"the archive unpacks to more than {MaxUnpackedBytes / 1024 / 1024 / 1024} GB.";
            }

            if (IsSuspiciouslyCompressed(entry))
            {
                return $"'{path}' unpacks to {entry.Size / entry.CompressedSize} times its packed size, "
                       + "which is not how a mod file compresses.";
            }

            if (!roots.Contains(root, StringComparer.Ordinal))
            {
                roots.Add(root);
            }

            files.Add(new PlannedFile(path, entry.Size, exists(path)));
        }

        if (files.Count == 0)
        {
            return "the archive holds no files, only folders.";
        }

        // Only server mods are loaded by the running SPT server, so only they need it restarted for
        // the new code to be the code that runs.
        bool restart = roots.Any(root =>
            root.StartsWith($"{Services.ConfigService.ServerDirName}/", StringComparison.OrdinalIgnoreCase));

        plan = new ArchivePlan(files, restart, roots);

        return null;
    }

    /// <summary>
    ///     An entry path as it will be used, or nothing when it is one that must never be used.
    ///
    ///     Rejected rather than sanitised: an archive whose paths need repairing is not one to guess
    ///     the intent of.
    /// </summary>
    internal static bool TryNormalize(string raw, out string path)
    {
        path = string.Empty;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string candidate = raw.Replace('\\', '/').Trim();

        // A leading slash is absolute, and so is a drive letter however it is spelled.
        if (candidate.StartsWith('/') || (candidate.Length >= 2 && candidate[1] == ':'))
        {
            return false;
        }

        var segments = new List<string>();
        foreach (string segment in candidate.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            // Not resolved against what came before: '..' anywhere is a refusal, so there is no
            // arithmetic to get wrong.
            if (segment == "..")
            {
                return false;
            }

            segments.Add(segment);
        }

        path = string.Join('/', segments);

        return path.Length > 0;
    }

    /// <summary>The allowed root this path sits under, or null when it sits under none.</summary>
    /// <summary>The root a path sits under, however it spelled it.</summary>
    private static string? MisspelledRootOf(string path) =>
        UploadRoots.Allowed.FirstOrDefault(root =>
            path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase));

    private static bool IsNarcoNetsOwn(string path, string modFolderRelative) =>
        modFolderRelative.Length > 0
        && (path.Equals(modFolderRelative, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(modFolderRelative + "/", StringComparison.OrdinalIgnoreCase));

    private static bool IsSuspiciouslyCompressed(ArchiveEntry entry) =>
        entry.CompressedSize > 0
        && entry.Size > RatioFloorBytes
        && entry.Size / entry.CompressedSize > MaxCompressionRatio;
}
