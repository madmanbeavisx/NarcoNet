using System.Runtime.InteropServices;

using Microsoft.Extensions.Logging;

namespace NarcoNet.Server.Utilities;

/// <summary>
///     Makes files and directories NarcoNet creates reachable by the human who administers the
///     server, which in a container is not the user the server runs as.
///
///     Two separate problems, both invisible until an admin tries to edit config.yaml over SSH:
///
///     <list type="number">
///       <item>
///         .NET creates files 0644 and directories 0755, so only the owner can write. An admin who
///         shares a group with the server — the usual way of arranging this — still cannot.
///       </item>
///       <item>
///         If the server runs as root, everything it writes is root-owned and nobody else can touch
///         it at all. When PUID/PGID are set, which is how these images are configured, we know who
///         the files were meant for and can hand them over.
///       </item>
///     </list>
///
///     Best effort throughout: every failure is ignored (or reported once). Not being able to widen
///     access is never a reason to fail a sync.
/// </summary>
internal static class CreatedFileAccess
{
    /// <summary>Owner and group may write; everyone may read. Matches how these volumes are shared.</summary>
    private const UnixFileMode FileMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite |
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite |
        UnixFileMode.OtherRead;

    /// <summary>As above plus traversal, which a directory is useless without.</summary>
    private const UnixFileMode DirectoryMode =
        FileMode |
        UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    /// <summary>
    ///     For a file whose contents are a credential. The admin still reaches it through the shared
    ///     group, which is the whole point of the modes above, but nobody else on the host does.
    /// </summary>
    private const UnixFileMode SecretMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;

    private static bool _ownershipWarningLogged;

    /// <summary>
    ///     Apply to a path NarcoNet has just created. No-op on Windows, where the inherited ACL is
    ///     already what an admin expects.
    /// </summary>
    public static void Apply(string path, ILogger logger, bool isDirectory = false) =>
        Apply(path, logger, isDirectory ? DirectoryMode : FileMode);

    /// <summary>
    ///     As <see cref="Apply(string, ILogger, bool)"/>, for a file that holds a credential:
    ///     readable by the admin's group and nobody else.
    /// </summary>
    public static void ApplyToSecret(string path, ILogger logger) => Apply(path, logger, SecretMode);

    private static void Apply(string path, ILogger logger, UnixFileMode mode)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return;
        }

        try
        {
            File.SetUnixFileMode(path, mode);
        }
        catch (Exception ex)
        {
            logger.LogDebug("NarcoNet: could not set permissions on '{Path}': {Reason}", path, ex.Message);
        }

        GiveToConfiguredUser(path, logger);
    }

    /// <summary>
    ///     Hand a path to the PUID/PGID the container was configured with. Only meaningful while
    ///     running as root — an unprivileged process cannot give a file away, and does not need to,
    ///     because it already owns what it creates.
    /// </summary>
    private static void GiveToConfiguredUser(string path, ILogger logger)
    {
        if (geteuid() != 0)
        {
            return;
        }

        if (!TryReadId("PUID", out uint uid) || !TryReadId("PGID", out uint gid))
        {
            if (!_ownershipWarningLogged)
            {
                _ownershipWarningLogged = true;
                logger.LogWarning(
                    "NarcoNet: the server is running as root, so files NarcoNet writes (config.yaml and the " +
                    "diagnostics in data/) are owned by root and cannot be edited from outside the container. " +
                    "Set PUID and PGID in your compose file to the user that administers the server.");
            }

            return;
        }

        if (chown(path, uid, gid) != 0 && !_ownershipWarningLogged)
        {
            _ownershipWarningLogged = true;
            logger.LogWarning("NarcoNet: could not give '{Path}' to {Uid}:{Gid} (errno {Errno}).",
                path, uid, gid, Marshal.GetLastPInvokeError());
        }
    }

    private static bool TryReadId(string variable, out uint id)
    {
        id = 0;
        string? raw = Environment.GetEnvironmentVariable(variable);
        return !string.IsNullOrWhiteSpace(raw) && uint.TryParse(raw.Trim(), out id);
    }

    // DllImport rather than LibraryImport: the source generator requires AllowUnsafeBlocks on the
    // whole project, which is a lot to turn on for two calls that take a path and two integers.
    [DllImport("libc", SetLastError = true)]
    private static extern int chown([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint owner, uint group);

    [DllImport("libc")]
    private static extern uint geteuid();
}
