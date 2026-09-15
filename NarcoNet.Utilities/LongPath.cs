namespace NarcoNet.Utilities;

/// <summary>
///     Windows extended-length paths for opening a <see cref="FileStream"/>.
/// </summary>
public static class LongPath
{
    private const int MaxPath = 260;

    /// <summary>
    ///     The path to open a <see cref="FileStream"/> on. Unity's Mono hands it to CreateFileW
    ///     unchanged, so on Windows a long one needs the <c>\\?\</c> prefix.
    /// </summary>
    public static string ForOpen(string path)
    {
#if NETFRAMEWORK
        if (Path.DirectorySeparatorChar == '\\')
        {
            return Extend(Path.GetFullPath(path));
        }
#endif
        return path;
    }

    /// <summary>
    ///     Adds <c>\\?\</c> to an absolute Windows path of <see cref="MaxPath"/> characters or more.
    ///     Windows does not normalise a prefixed path, so the input must already be full.
    /// </summary>
    public static string Extend(string fullPath)
    {
        if (fullPath.Length < MaxPath
            || fullPath.StartsWith(@"\\?\", StringComparison.Ordinal)
            || fullPath.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return fullPath;
        }

        string windows = fullPath.Replace('/', '\\');

        if (windows.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return @"\\?\UNC\" + windows.Substring(2);
        }

        if (windows.Length >= 3 && windows[1] == ':' && windows[2] == '\\')
        {
            return @"\\?\" + windows;
        }

        return fullPath;
    }
}
