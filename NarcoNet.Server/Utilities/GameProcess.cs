using System.Diagnostics;

namespace NarcoNet.Server.Utilities;

/// <summary>
///     Whether the game is running on the machine the server is running on.
///
///     Not the far-fetched case it sounds like: the admin is usually a player hosting for friends,
///     on the box they play on. When they are mid-session and install a client mod, the running game
///     has those files open and keeps the old code until they quit — which looks exactly like the
///     upload having failed.
/// </summary>
internal static class GameProcess
{
    /// <summary>Windows names a process after its executable, less the extension.</summary>
    private const string Name = "EscapeFromTarkov";

    public static bool IsRunning()
    {
        try
        {
            return Process.GetProcessesByName(Name).Length > 0;
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException
                                     or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            // A container cannot see the host's processes, and does not need to: the game is not in
            // there with it. Unknown reads as "no warning to give", never as an error.
            return false;
        }
    }
}
