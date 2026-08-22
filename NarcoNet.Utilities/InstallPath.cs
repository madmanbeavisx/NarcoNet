namespace NarcoNet.Utilities;

/// <summary>
///     Turning a path the server named into an absolute one, without letting it out of the install.
///
///     Sync path lists are validated when they arrive (ClientInitializationService.ValidateSyncPaths),
///     but the file names inside a hash listing were not: they went straight into
///     <see cref="Path.Combine(string, string)"/>. A listing naming <c>../../../</c> anything, or an absolute path,
///     therefore reached the filesystem — and <see cref="Path.Combine(string, string)"/> hands back a rooted second
///     argument verbatim, dropping the base entirely. A client trusts its own server, but "trusted"
///     has to stop at the edge of the game folder: nothing NarcoNet syncs lives outside it.
/// </summary>
public static class InstallPath
{
    /// <summary>
    ///     Resolve <paramref name="relative"/> under <paramref name="root"/>, or fail if it lands
    ///     anywhere else. Callers log and skip: one bad entry is not worth abandoning a sync over.
    /// </summary>
    public static bool TryResolve(string root, string relative, out string fullPath)
    {
        fullPath = string.Empty;

        if (string.IsNullOrWhiteSpace(relative))
        {
            return false;
        }

        // Refused before Path.Combine rather than after, because Combine would return it unchanged
        // and the containment check below would then be measuring the wrong thing.
        if (IsRootedOnAnyPlatform(relative))
        {
            return false;
        }

        string resolvedRoot;
        string candidate;
        try
        {
            resolvedRoot = Path.GetFullPath(root)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            candidate = Path.GetFullPath(Path.Combine(resolvedRoot, relative));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // A path the platform will not parse is one we are certainly not writing to.
            return false;
        }

        // The separator is what makes this a containment test and not a prefix test: without it a
        // root of 'C:\SPT' would happily contain 'C:\SPTbackup'. It also rules out the root itself,
        // which nothing should ever be asked to create or delete.
        if (!candidate.StartsWith(resolvedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        fullPath = candidate;
        return true;
    }

    /// <summary>
    ///     Absolute by the rules of <em>either</em> platform, not just the one running.
    ///
    ///     <see cref="Path.IsPathRooted(string)"/> answers for the current platform only: on Linux
    ///     'C:\Windows\evil.dll' is a relative path with an odd name, and the drive letter means
    ///     nothing. Harmless there, but it makes whether a path is refused depend on which OS the
    ///     code runs on — and the server that names it is usually not the machine that resolves it.
    ///     No file inside a game install is legitimately named this way, so refusing both costs
    ///     nothing.
    /// </summary>
    private static bool IsRootedOnAnyPlatform(string path)
    {
        if (Path.IsPathRooted(path))
        {
            return true;
        }

        // Unix-absolute, or a Windows UNC / drive-relative root.
        if (path[0] == '/' || path[0] == '\\')
        {
            return true;
        }

        // 'C:' and friends, whether or not a separator follows.
        return path.Length >= 2 && path[1] == ':';
    }

    /// <summary>
    ///     One wording for the log, so the same refusal reads the same wherever it is reported.
    /// </summary>
    public static string RefusalMessage(string relative, string root) =>
        $"NarcoNet: refusing to touch '{relative}' — it resolves outside the install at '{root}'. " +
        "The server should only ever name paths inside the game folder; nothing was written or deleted.";
}
