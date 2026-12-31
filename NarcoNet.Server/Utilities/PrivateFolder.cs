namespace NarcoNet.Server.Utilities;

/// <summary>
///     A folder, or a single file, whose contents never leave this server, whatever the config says and whatever name
///     they are reached under.
///
///     Decided on where a path really leads rather than on how it is spelled: a link inside a sync
///     path can point into the folder, or at something above it.
/// </summary>
public sealed class PrivateFolder(string folder)
{
    /// <summary>More links than this in one path is a loop.</summary>
    private const int MaxLinks = 40;

    private readonly string _folder = Path.GetFullPath(folder);

    /// <summary>Whether <paramref name="path" /> is the folder or anything in it. Follows links.</summary>
    public bool Contains(string path) =>
        IsWithin(_folder, Path.GetFullPath(path)) || IsWithin(RealPath(_folder), RealPath(path));

    /// <summary>
    ///     The same answer for an entry of a directory already known to be outside, without following
    ///     anything for the ordinary ones: from outside, the only ways in are a link and an entry
    ///     carrying the folder's own name.
    /// </summary>
    public bool ContainsEntry(FileSystemInfo entry) =>
        (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)
         || entry.Name.Equals(Path.GetFileName(_folder), StringComparison.OrdinalIgnoreCase)
         || entry.Name.Equals(Path.GetFileName(RealPath(_folder)), StringComparison.OrdinalIgnoreCase))
        && Contains(entry.FullName);

    /// <summary>Without regard to case on every platform: refusing one file too many is the safe mistake.</summary>
    private static bool IsWithin(string folder, string path) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    /// <summary>The path with every link along it replaced by what it points at.</summary>
    private static string RealPath(string path)
    {
        var links = 0;

        return Follow(Path.GetFullPath(path), ref links);
    }

    private static string Follow(string path, ref int links)
    {
        string current = Path.GetPathRoot(path)!;

        foreach (string segment in path[current.Length..]
                     .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);

            // Null for anything that is not a link, and for what does not exist: the data folder is
            // only created once there is something to put in it.
            var step = new DirectoryInfo(current);
            if (step.LinkTarget is null || step.ResolveLinkTarget(returnFinalTarget: false) is not { } target)
            {
                continue;
            }

            if (++links > MaxLinks)
            {
                throw new IOException($"Too many links in '{path}'");
            }

            // The target may itself sit behind a link.
            current = Follow(Path.GetFullPath(target.FullName), ref links);
        }

        return current;
    }
}
