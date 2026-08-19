using NarcoNet.Server.Services;
using NarcoNet.Server.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Fixed <see cref="ServerPathService" /> layouts for tests, so nothing depends on where the
///     test host happens to be running from.
/// </summary>
internal static class TestPaths
{
    /// <summary>Game root at CWD/.., which is where the pre-alias code resolved it. Never aliased.</summary>
    public static ServerPathService FromCurrentDirectory() =>
        ServerPathService.ForRoot(Path.Combine(Directory.GetCurrentDirectory(), ".."));

    /// <summary>Stock layout: the server directory is already named canonically, so mapping is identity.</summary>
    public static ServerPathService Stock(string gameRoot) => ServerPathService.ForRoot(gameRoot);

    /// <summary>
    ///     Docker layout: the server directory on disk is 'spt' while clients are served
    ///     '<see cref="ServerDirAlias.CanonicalServerDir" />'.
    /// </summary>
    public static ServerPathService Aliased(string gameRoot, string serverDirName = "spt") =>
        ServerPathService.ForRoot(gameRoot, serverDirName);
}
