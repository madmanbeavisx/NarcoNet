namespace NarcoNet.Utilities;

/// <summary>
///     Writing a file so that it either lands whole or does not land at all.
///
///     Content goes to a scratch file beside the destination, and the destination changes only when
///     <see cref="Commit"/> is called. Downloads used to write straight to the destination, so an
///     interrupted one left a truncated file behind — and for a sync path that does not require a
///     restart, the destination is the live game folder rather than the staging area, which meant
///     BepInEx could be handed half a DLL on the next start.
///
///     Beside the destination, not in a temp directory: the promotion is a rename, and a rename
///     across volumes degrades into a copy, which would put the window straight back.
/// </summary>
public sealed class AtomicFile : IDisposable
{
    private readonly string _destination;
    private bool _committed;

    private AtomicFile(string destination, string partPath)
    {
        _destination = destination;
        PartPath = partPath;
    }

    /// <summary>Where to write. Nothing else should touch the destination until <see cref="Commit"/>.</summary>
    public string PartPath { get; }

    /// <summary>
    ///     Start writing towards <paramref name="destination"/>. The name is unique, so a retry or a
    ///     second run over the same file cannot collide with debris an earlier one left behind.
    /// </summary>
    public static AtomicFile Begin(string destination)
    {
        string directory = Path.GetDirectoryName(destination) ?? string.Empty;
        string name = Path.GetFileName(destination);
        string partPath = Path.Combine(
            directory, $".{name}.{Guid.NewGuid():N}{NarcoNetConstants.PartExtension}");

        return new AtomicFile(destination, partPath);
    }

    /// <summary>
    ///     Put the finished content where it belongs. The caller must have closed its writer first.
    ///
    ///     <c>File.Move(string, string, bool)</c> does not exist on net472, so the destination is
    ///     removed first. That leaves a moment with no file rather than a moment with half of one,
    ///     which is the trade worth making: a missing file is downloaded again on the next run,
    ///     while a truncated one is something the game tries to load.
    /// </summary>
    public void Commit()
    {
        if (File.Exists(_destination))
        {
            File.Delete(_destination);
        }

        File.Move(PartPath, _destination);
        _committed = true;
    }

    /// <summary>
    ///     Drops the scratch file unless it was committed. Best effort: failing to clean up scratch
    ///     is not worth turning into the error the caller reports, and the next start sweeps
    ///     whatever is left (see NarcoPlugin.CleanupTransientFiles).
    /// </summary>
    public void Dispose()
    {
        if (_committed)
        {
            return;
        }

        try
        {
            if (File.Exists(PartPath))
            {
                File.Delete(PartPath);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left for the sweep.
        }
    }
}
