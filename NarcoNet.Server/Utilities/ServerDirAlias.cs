namespace NarcoNet.Server.Utilities;

/// <summary>
///     Maps the server directory between the canonical name every config file and every wire path
///     uses, and the name it actually has on disk.
///
///     SPT 4.1 renamed the server directory to 'SPT_Runtime', but the official Docker image
///     (ghcr.io/sp-tushonka/server-csharp) installs to /opt/spt, so from the game root it is 'spt'.
///     Clients must still be told 'SPT_Runtime', because that is what a Windows install has.
///
///     Pure by design — detection lives in <see cref="Services.ServerPathService"/> so the mapping
///     itself is testable without a filesystem.
/// </summary>
public sealed class ServerDirAlias
{
    /// <summary>Server directory name used in config files and on the wire, always.</summary>
    public const string CanonicalServerDir = "SPT_Runtime";

    /// <summary>Absolute path of the game root — the parent of the server directory.</summary>
    public string GameRoot { get; }

    /// <summary>Name the server directory actually has on disk, e.g. "spt" or "SPT_Runtime".</summary>
    public string ActualServerDir { get; }

    /// <summary>False when the two names agree, in which case every mapping is identity.</summary>
    public bool IsAliased { get; }

    public ServerDirAlias(string gameRoot, string actualServerDir)
    {
        GameRoot = Path.GetFullPath(gameRoot);
        ActualServerDir = string.IsNullOrWhiteSpace(actualServerDir) ? CanonicalServerDir : actualServerDir.Trim();
        IsAliased = !ActualServerDir.Equals(CanonicalServerDir, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Identity mapping, for a stock install and for tests.</summary>
    public static ServerDirAlias Identity(string gameRoot) => new(gameRoot, CanonicalServerDir);

    /// <summary>Canonical to on-disk. Applied to anything read from the config before it meets a filesystem.</summary>
    public string ToDisk(string canonical) => Rewrite(canonical, CanonicalServerDir, ActualServerDir);

    /// <summary>On-disk to canonical. Applied at the wire edge, to paths produced by walking the disk.</summary>
    public string ToCanonical(string disk) => Rewrite(disk, ActualServerDir, CanonicalServerDir);

    /// <summary>Resolve a gameroot-relative canonical path to an absolute on-disk path.</summary>
    public string ResolveFullPath(string canonical) =>
        Path.GetFullPath(Path.Combine(GameRoot, ToDisk(canonical)));

    /// <summary>
    ///     True when a path is spelled with the on-disk server directory rather than the canonical
    ///     one. Only meaningful while aliased, and only used to keep a file addressable under one
    ///     name over HTTP: the disk spelling is not rewritten by <see cref="ToDisk"/>, so it would
    ///     otherwise resolve inside a sync path root and pass the containment check.
    /// </summary>
    public bool IsDiskSpelling(string path) =>
        IsAliased && FirstSegment(path).Equals(ActualServerDir, StringComparison.OrdinalIgnoreCase);

    /// <summary>First path segment, forward-slash normalised. The whole path when there is no separator.</summary>
    public static string FirstSegment(string path)
    {
        string unix = PathHelper.ToUnixPath(path);
        int slash = unix.IndexOf('/');
        return slash < 0 ? unix : unix[..slash];
    }

    /// <summary>
    ///     Rewrite the first path segment, full-segment and case-insensitive, leaving the rest
    ///     verbatim. 'BepInEx/...' is untouched, and so is 'SPT_RuntimeBackup/' — a prefix is not a
    ///     segment.
    /// </summary>
    private string Rewrite(string path, string from, string to)
    {
        string unix = PathHelper.ToUnixPath(path);
        if (!IsAliased || unix.Length == 0)
        {
            return unix;
        }

        int slash = unix.IndexOf('/');
        string first = slash < 0 ? unix : unix[..slash];

        return first.Equals(from, StringComparison.OrdinalIgnoreCase)
            ? slash < 0 ? to : to + unix[slash..]
            : unix;
    }
}
