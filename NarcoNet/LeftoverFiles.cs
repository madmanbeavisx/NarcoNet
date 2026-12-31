using BepInEx.Logging;

using NarcoNet.Utilities;

namespace NarcoNet;

/// <summary>Scratch files that an earlier run could not take away itself.</summary>
public static class LeftoverFiles
{
    /// <summary>
    ///     Removes the scratch files a previous run left inside the sync paths.
    ///
    ///     <c>.narconet_old</c> is a DLL that was memory-mapped when we updated it — we renamed it
    ///     out of the way and copied the new version. Now that the process restarted, it is no
    ///     longer mapped and can go. <c>.narconet_part</c> is a download that never finished; the
    ///     one that did was renamed over its destination, so anything still carrying the suffix
    ///     belongs to a run that was killed.
    /// </summary>
    /// <param name="gameRoot">The game folder.</param>
    /// <param name="roots">
    ///     Gameroot-relative directories to sweep. Both kinds only ever appear inside sync paths, so
    ///     scanning the whole install was both unnecessary and slow: a full recursive walk of a 40+ GB
    ///     game folder ran on the main thread before the first yield, stalling startup for seconds.
    /// </param>
    /// <param name="logger">Told what was cleaned up and what could not be.</param>
    public static void Sweep(string gameRoot, IEnumerable<string> roots, ManualLogSource logger)
    {
        string[] suffixes = [NarcoNetConstants.OldExtension, NarcoNetConstants.PartExtension];

        foreach (string root in roots)
        {
            if (!InstallPath.TryResolve(gameRoot, root, out string fullRoot))
            {
                logger.LogError(InstallPath.RefusalMessage(root, gameRoot));
                continue;
            }

            try
            {
                // A sync path may target a single file; its scratch files land beside it.
                string searchDir = Directory.Exists(fullRoot) ? fullRoot : Path.GetDirectoryName(fullRoot) ?? string.Empty;
                if (string.IsNullOrEmpty(searchDir) || !Directory.Exists(searchDir))
                {
                    continue;
                }

                foreach (string suffix in suffixes)
                {
                    foreach (string file in Directory.GetFiles(searchDir, "*" + suffix, SearchOption.AllDirectories))
                    {
                        try
                        {
                            File.Delete(file);
                            EmptiedFolders.RemoveAbove(gameRoot, Path.GetRelativePath(gameRoot, file));
                            logger.LogDebug($"Cleaned up leftover file: {file}");
                        }
                        catch (Exception ex)
                        {
                            logger.LogWarning($"Could not delete {file}: {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning($"Error during leftover file cleanup under '{root}': {ex.Message}");
            }
        }
    }
}
