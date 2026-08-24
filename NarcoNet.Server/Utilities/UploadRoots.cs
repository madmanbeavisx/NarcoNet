using NarcoNet.Server.Services;

namespace NarcoNet.Server.Utilities;

/// <summary>
///     Where an uploaded archive is allowed to write.
///
///     An SPT mod is client plugins, a server mod, a few assemblies beside the game's own, or a mix
///     of those. Anything outside these roots is refused, so an archive cannot reach the game
///     executable, the launcher, or NarcoNet itself.
///
///     BepInEx/core is absent on purpose: a mod replacing the loader would break every client at
///     once, and nothing on the server would notice.
/// </summary>
internal static class UploadRoots
{
    /// <summary>Game-root-relative, forward slashes, no trailing separator.</summary>
    public static readonly string[] Allowed =
    [
        "BepInEx/plugins",
        "BepInEx/patchers",
        "BepInEx/config",
        $"{ConfigService.ServerDirName}/user/mods",
        $"{ConfigService.GameDataDirName}/Managed",
    ];
}
