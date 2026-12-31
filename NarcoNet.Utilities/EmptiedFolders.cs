namespace NarcoNet.Utilities;

/// <summary>
///     Takes away folders that a removal left empty.
///
///     The client lists an empty folder as an entry of its own. One that stays behind is then something
///     the server does not have, and the player is asked about it at the next start.
/// </summary>
public static class EmptiedFolders
{
    /// <summary>Folders that mods are installed in, besides everything at the top and right under BepInEx.</summary>
    private static readonly HashSet<string> Permanent = new(StringComparer.OrdinalIgnoreCase)
    {
        "SPT_Runtime/user", "SPT_Runtime/user/mods", "SPT/user", "SPT/user/mods", "user/mods",
    };

    /// <summary>
    ///     Removes the folder that <paramref name="removed"/> was in if nothing is left in it, and then
    ///     the ones above it in the same way. The folders that mods are installed in always stay, and so
    ///     does a link to a folder elsewhere.
    ///
    ///     Never throws: a folder that stays is no reason to call the removal itself failed.
    /// </summary>
    /// <param name="root">The game folder.</param>
    /// <param name="removed">What is gone, from the game folder on.</param>
    public static void RemoveAbove(string root, string removed)
    {
        string path = removed.Replace('\\', '/');
        for (int end = path.LastIndexOf('/'); end > 0; end = path.LastIndexOf('/'))
        {
            path = path[..end];
            if (!InstallPath.TryResolve(root, path, out string folder)
                || IsPermanent(Path.GetRelativePath(root, folder).Replace('\\', '/'))
                || !TryRemove(folder))
            {
                return;
            }
        }
    }

    private static bool IsPermanent(string folder)
    {
        string[] parts = folder.Split('/');
        return parts.Length == 1
            || (parts.Length == 2 && parts[0].Equals("BepInEx", StringComparison.OrdinalIgnoreCase))
            || Permanent.Contains(folder);
    }

    /// <returns>Whether the folder is gone.</returns>
    private static bool TryRemove(string folder)
    {
        try
        {
            if (!Directory.Exists(folder))
            {
                return true;
            }

            if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)
                || Directory.EnumerateFileSystemEntries(folder).Any())
            {
                return false;
            }

            Directory.Delete(folder);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
