namespace NarcoNet.Utilities;

/// <summary>
///     One directory (or single file) the server keeps in sync with its clients.
///
///     <c>Enabled</c> is whether the path syncs by default; false makes it opt-in, advertised but
///     not synced until the player asks. <c>Optional</c> is the opposite case — on by default, but
///     the player may decline. <c>Enforced</c> beats both: the player gets no say at all.
///
///     <c>Retired</c> is not a setting an admin writes. The server derives it for a path that used
///     to be served and is now gone, and advertises it with an empty listing so clients uninstall
///     their copies.
///
///     <c>Auto</c> records that the admin wrote <c>enabled: auto</c> and the server is deciding
///     <c>Enabled</c> from what is on disk. Server-side only — clients are told the answer, never
///     the question, so it has no place in <c>SyncPathDto</c>.
/// </summary>
public record SyncPath(
    string Path,
    string Name = "",
    bool Enabled = true,
    bool Enforced = false,
    bool Silent = false,
    bool RestartRequired = true,
    bool Optional = false,
    bool Retired = false,
    bool Auto = false)
{
    public string Name { get; init; } = string.IsNullOrEmpty(Name) ? Path : Name;

    /// <summary>
    ///     Does the player get a real say over this path?
    ///
    ///     Two ways to be a choice: opt-in (<c>Enabled=false</c>, starts unticked) or opt-out
    ///     (<c>Optional=true</c>, starts ticked). Either way the server has the last word — an
    ///     enforced path is never one, and neither is one that no longer exists.
    /// </summary>
    public bool IsChoice => (Optional || !Enabled) && !Enforced && !Retired;
}
