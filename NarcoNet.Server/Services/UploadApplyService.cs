using JetBrains.Annotations;

using Microsoft.Extensions.Logging;

using NarcoNet.Server.Utilities;
using NarcoNet.Utilities;

using SPTarkov.DI.Annotations;

namespace NarcoNet.Server.Services;

/// <summary>One file that was written, and what it cost to write it.</summary>
internal sealed record AppliedFile(string Path, bool Replaced, bool RenamedAside);

/// <summary>
///     What installing an archive did. Reported even when it failed part way — an install is not a
///     transaction, and saying nothing about a half-installed mod is worse than saying so.
/// </summary>
internal sealed record ApplyResult(
    IReadOnlyList<AppliedFile> Files,
    bool RestartRequired,
    string? Failure);

/// <summary>
///     Unpacks a staged archive into the game root. The first and only point at which an upload
///     changes anything outside NarcoNet's data folder.
/// </summary>
[Injectable(InjectionType = InjectionType.Singleton)]
[UsedImplicitly]
public class UploadApplyService(ILogger<UploadApplyService> logger, ServerPathService paths)
{
    /// <summary>
    ///     Delete the copies left behind by files that could not be replaced in place.
    ///
    ///     Run at startup, which is the one moment nothing has them open: whatever was holding a file
    ///     last time this server ran is not holding it now. Bounded to the configured sync paths, so
    ///     a stray file elsewhere in the game root is left alone.
    /// </summary>
    internal void SweepRenamedAside(IEnumerable<string> syncPaths)
    {
        var swept = 0;

        foreach (string syncPath in syncPaths)
        {
            string root = paths.ResolveFullPath(syncPath);
            if (!Directory.Exists(root))
            {
                continue;
            }

            IEnumerable<string> leftovers;

            try
            {
                leftovers = Directory.EnumerateFiles(
                    root, "*" + NarcoNetConstants.OldExtension, SearchOption.AllDirectories);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (string leftover in leftovers)
            {
                try
                {
                    File.Delete(leftover);
                    swept++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Still held, which on a server that never stopped is possible. Next start.
                    logger.LogDebug("NarcoNet: '{Path}' is still held; leaving it.", leftover);
                }
            }
        }

        if (swept > 0)
        {
            logger.LogInformation(
                "NarcoNet: cleared {Count} file(s) replaced while in use on a previous run.", swept);
        }
    }

    /// <summary>
    ///     Write every file the archive holds, merging into what is already there.
    ///
    ///     Merged rather than swapped: mods write into their own folders — logs, caches, settings a
    ///     player edited — and replacing the directory would take those with it.
    /// </summary>
    internal ApplyResult Apply(string archivePath, IReadOnlyList<PlannedFile> planned)
    {
        var byPath = planned.ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
        var applied = new List<AppliedFile>();
        string? failure = null;

        try
        {
            ArchiveReader.ForEachFile(archivePath, (raw, stream) =>
            {
                if (failure != null)
                {
                    return;
                }

                // Normalised the same way it was when the plan was built, and only written if the
                // plan has it: the listing and the contents are two reads of the same file, and only
                // the listing was checked.
                if (!ArchiveInspection.TryNormalize(raw, out string path)
                    || !byPath.TryGetValue(path, out PlannedFile? file))
                {
                    failure = $"'{raw}' is in the archive but not in the plan it was checked against.";

                    return;
                }

                try
                {
                    applied.Add(Write(file, stream));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    failure = $"could not write '{path}' ({e.Message}).";
                }
            });
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or IOException
                                     or UnauthorizedAccessException)
        {
            failure = $"the archive stopped being readable part way through ({e.Message}).";
        }

        // A file renamed aside means the old one is still the one loaded, so the same restart that
        // activates a server mod is what activates this.
        bool restart = applied.Any(file => file.RenamedAside)
                       || applied.Any(file => file.Path.StartsWith(
                           ConfigService.ServerDirName + "/", StringComparison.OrdinalIgnoreCase));

        if (failure != null)
        {
            logger.LogError(
                "NarcoNet: installing stopped after {Count} file(s) — {Reason} What was written is in place.",
                applied.Count, failure);
        }
        else
        {
            logger.LogInformation(
                "NarcoNet: installed {Count} file(s){Restart}.",
                applied.Count, restart ? ", and a server restart is needed to activate them" : string.Empty);
        }

        return new ApplyResult(applied, restart, failure);
    }

    /// <summary>
    ///     Write one file, going around a lock if there is one.
    ///
    ///     On Windows a file another process has mapped cannot be overwritten, but it can be renamed
    ///     out of the way — which is how the client already replaces a plugin the game is holding. The
    ///     server hits this as its normal case rather than its rare one: it is by definition running
    ///     when asked to replace its own mods.
    /// </summary>
    private AppliedFile Write(PlannedFile file, Stream contents)
    {
        string destination = paths.ResolveFullPath(file.Path);
        string directory = Path.GetDirectoryName(destination)!;

        Directory.CreateDirectory(directory);

        bool existed = File.Exists(destination);
        bool renamed = false;

        // Opened before the entry is read, not after: an entry stream runs forwards once, so a failed
        // write cannot be retried with it. Getting the handle is also where a lock makes itself known.
        FileStream target;

        try
        {
            target = File.Create(destination);
        }
        catch (Exception e) when (existed && e is IOException or UnauthorizedAccessException)
        {
            MoveAside(destination);
            target = File.Create(destination);
            renamed = true;

            logger.LogInformation(
                "NarcoNet: '{Path}' was in use, so the old copy was renamed aside. The new one takes "
                + "effect after a restart.", file.Path);
        }

        using (target)
        {
            contents.CopyTo(target);
        }

        return new AppliedFile(file.Path, existed, renamed);
    }

    /// <summary>
    ///     Rename a file a process is holding, which Windows allows where it refuses an overwrite.
    ///     The copy left behind is swept on a later start, once nothing has it open.
    /// </summary>
    private void MoveAside(string destination)
    {
        string aside = destination + NarcoNetConstants.OldExtension;

        // Left by an earlier replacement. Deletable now if whatever held it has since gone; if not,
        // the move below throws and the caller reports it rather than guessing a second name.
        if (File.Exists(aside))
        {
            try
            {
                File.Delete(aside);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug("NarcoNet: '{Path}' is still held; leaving it.", aside);
            }
        }

        File.Move(destination, aside);
    }
}
