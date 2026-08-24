namespace NarcoNet.Server.Models;

/// <summary>
///     Whether an admin holding the key may install mods through the API, and how large an archive
///     may be.
///
///     Off unless asked for. Writing a mod into the game root is writing code every client will
///     download and run, so it is not something a server should offer because it happened to be
///     updated.
/// </summary>
public sealed record UploadSettings(bool Enabled, int MaxArchiveSizeMb)
{
    /// <summary>What a server that has never heard of the option gets.</summary>
    public static readonly UploadSettings Disabled = new(false, 0);

    /// <summary>
    ///     The configured cap, or null when there is none and free disk is the only limit. Zero and
    ///     negative both read as "no cap": an admin writing 0 means "no cap", not "refuse everything".
    /// </summary>
    public long? MaxArchiveBytes => MaxArchiveSizeMb > 0 ? MaxArchiveSizeMb * 1024L * 1024L : null;
}
