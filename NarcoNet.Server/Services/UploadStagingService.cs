using JetBrains.Annotations;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;

using NarcoNet.Server.Models;
using NarcoNet.Server.Utilities;

using SPTarkov.DI.Annotations;

namespace NarcoNet.Server.Services;

/// <summary>What an upload attempt came to. Status is the one the client is answered with.</summary>
internal sealed record UploadOutcome(int Status, string Message, StagedArchive? Staged = null);

/// <summary>An archive on disk that has passed every check, and what it would do.</summary>
internal sealed record StagedArchive(string Id, string Name, string Path, long Bytes, ArchivePlan Plan);

/// <summary>
///     Takes an uploaded archive off the wire and puts it somewhere safe, and nothing else. What is
///     inside it is still entirely unknown at the end of this.
///
///     Staged inside NarcoNet's data folder because that is the one place never served: an archive
///     landing anywhere under a sync path would be handed to clients while it was still arriving.
/// </summary>
[Injectable(InjectionType = InjectionType.Singleton)]
[UsedImplicitly]
public class UploadStagingService(ILogger<UploadStagingService> logger)
{
    internal const string StagingDirectoryName = "staging";

    /// <summary>Room left over after the archive, so staging cannot fill the volume exactly.</summary>
    private const long FreeSpaceMargin = 256L * 1024 * 1024;

    /// <summary>
    ///     One upload at a time. The client owns the queue: it knows which archive it is waiting on
    ///     and can say so, where a server-side queue would only make requests hang.
    /// </summary>
    private readonly SemaphoreSlim _inFlight = new(1, 1);

    /// <summary>Set at startup, alongside the diagnostics directory.</summary>
    internal string? StagingRoot { get; set; }

    /// <summary>
    ///     Clear anything a previous run left behind. Nothing can legitimately be in flight while the
    ///     server is starting, so whatever is here is the debris of an upload that never finished.
    /// </summary>
    internal void SweepAbandoned()
    {
        if (StagingRoot == null || !Directory.Exists(StagingRoot))
        {
            return;
        }

        foreach (string directory in Directory.EnumerateDirectories(StagingRoot))
        {
            try
            {
                Directory.Delete(directory, recursive: true);
                logger.LogInformation("NarcoNet: cleared an unfinished upload left in '{Directory}'.", directory);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("NarcoNet: could not clear '{Directory}' ({Reason}).", directory, e.Message);
            }
        }
    }

    /// <summary>
    ///     Everything that can refuse an upload, then the upload.
    ///
    ///     The order is the point: the key, the name, the cap and free disk are all settled before the
    ///     body is touched, so a client sending Expect: 100-continue is turned away in milliseconds
    ///     rather than after pushing gigabytes.
    /// </summary>
    internal async Task<UploadOutcome> StageAsync(
        HttpContext context, string? name, UploadSettings settings, CancellationToken cancellationToken)
    {
        if (!TryCleanName(name, out string? cleanName))
        {
            return new UploadOutcome(400,
                "NarcoNet: 'name' must be a bare file name — no directories, and one of .zip or .7z.");
        }

        if (StagingRoot == null)
        {
            return new UploadOutcome(503, "NarcoNet: the server is still starting.");
        }

        long? declared = context.Request.ContentLength;
        long? cap = settings.MaxArchiveBytes;

        if (cap != null && declared > cap)
        {
            return new UploadOutcome(413,
                $"NarcoNet: {Bytes(declared.Value)} is over this server's {Bytes(cap.Value)} limit.");
        }

        if (declared != null && !HasRoomFor(declared.Value, out long free))
        {
            return new UploadOutcome(413,
                $"NarcoNet: {Bytes(declared.Value)} will not fit — {Bytes(free)} free where uploads are staged.");
        }

        if (!await _inFlight.WaitAsync(0, cancellationToken))
        {
            return new UploadOutcome(409, "NarcoNet: another upload is already in flight. Send them one at a time.");
        }

        try
        {
            return await ReceiveAsync(context, cleanName, cap, cancellationToken);
        }
        finally
        {
            _inFlight.Release();
        }
    }

    private async Task<UploadOutcome> ReceiveAsync(
        HttpContext context, string name, long? cap, CancellationToken cancellationToken)
    {
        // Kestrel caps a body at 30 MB by default and SPT never raises it, so a mod archive would be
        // cut off mid-upload. Lifted for this request alone, and only ever after the checks above:
        // the feature turns read-only the moment anything touches the body.
        IHttpMaxRequestBodySizeFeature? limit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limit is { IsReadOnly: false })
        {
            limit.MaxRequestBodySize = null;
        }

        string id = Guid.NewGuid().ToString("N");
        string directory = Path.Combine(StagingRoot!, id);
        string archive = Path.Combine(directory, name);

        try
        {
            Directory.CreateDirectory(directory);
            CreatedFileAccess.Apply(directory, logger, isDirectory: true);

            long written = await CopyToAsync(context.Request.Body, archive, cap, cancellationToken);

            if (written < 0)
            {
                Discard(directory);

                return new UploadOutcome(413,
                    $"NarcoNet: the upload went past this server's {Bytes(cap!.Value)} limit and was stopped.");
            }

            UploadOutcome inspected = Inspect(id, name, archive, written);
            if (inspected.Staged == null)
            {
                Discard(directory);
            }

            return inspected;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Discard(directory);
            logger.LogWarning("NarcoNet: could not stage '{Name}' ({Reason}).", name, e.Message);

            return new UploadOutcome(500, $"NarcoNet: could not write the upload to disk ({e.Message}).");
        }
        catch (OperationCanceledException)
        {
            // The client went away mid-upload. Its half-written archive is of no use to anyone.
            Discard(directory);

            throw;
        }
    }

    /// <summary>
    ///     Open what arrived and decide whether it may go anywhere near the game root.
    ///
    ///     Everything is judged from the entry listing, so an archive is refused without a byte of it
    ///     being written outside staging. A refusal names the entry that caused it: an admin whose mod
    ///     is rejected needs to know which file to look at.
    /// </summary>
    private UploadOutcome Inspect(string id, string name, string archivePath, long bytes)
    {
        IReadOnlyList<ArchiveEntry> entries;

        try
        {
            entries = ArchiveReader.List(archivePath);
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or IndexOutOfRangeException
                                      or ArgumentException or EndOfStreamException)
        {
            // A parser fed a stranger's file. Whatever it disliked, the answer is the same.
            logger.LogWarning("NarcoNet: '{Name}' could not be read as an archive ({Reason}).", name, e.Message);

            return new UploadOutcome(400, $"NarcoNet: '{name}' is not a readable archive ({e.Message}).");
        }

        string? refusal = ArchiveInspection.Inspect(entries, ModFolderRelative, Exists, out ArchivePlan? plan);

        if (refusal != null || plan == null)
        {
            logger.LogWarning("NarcoNet: refused '{Name}' — {Reason}", name, refusal);

            return new UploadOutcome(422, $"NarcoNet: '{name}' was refused — {refusal}");
        }

        logger.LogInformation(
            "NarcoNet: staged '{Name}' ({Size}) as {Id} — {Count} file(s) under {Roots}. "
            + "Nothing has been installed.",
            name, Bytes(bytes), id, plan.Files.Count, string.Join(", ", plan.Roots));

        return new UploadOutcome(202, "staged", new StagedArchive(id, name, archivePath, bytes, plan));
    }

    /// <summary>
    ///     Find a staged archive by the Id it was accepted under, and re-check it.
    ///
    ///     Checked again rather than trusting the plan from the upload: the archive has not changed,
    ///     but the game root may have, and re-reading a listing costs nothing next to installing the
    ///     wrong thing.
    /// </summary>
    internal UploadOutcome Reopen(string? id)
    {
        if (StagingRoot == null || string.IsNullOrWhiteSpace(id) || id != Path.GetFileName(id))
        {
            return new UploadOutcome(404, "NarcoNet: nothing is staged under that id.");
        }

        string directory = Path.Combine(StagingRoot, id);
        string? archive = Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory).FirstOrDefault(ArchiveReader.IsSupported)
            : null;

        if (archive == null)
        {
            return new UploadOutcome(404, "NarcoNet: nothing is staged under that id.");
        }

        return Inspect(id, Path.GetFileName(archive), archive, new FileInfo(archive).Length);
    }

    /// <summary>Throw a staged archive away, whether or not it is there.</summary>
    internal void DiscardStaged(string? id)
    {
        if (StagingRoot == null || string.IsNullOrWhiteSpace(id) || id != Path.GetFileName(id))
        {
            return;
        }

        Discard(Path.Combine(StagingRoot, id));
    }

    /// <summary>Where NarcoNet itself lives, game-root-relative, so an archive cannot overwrite it.</summary>
    internal string ModFolderRelative { get; set; } = string.Empty;

    /// <summary>Whether a game-root-relative path is already there, which decides add from replace.</summary>
    internal Func<string, bool> Exists { get; set; } = _ => false;

    /// <summary>
    ///     Streamed, never buffered: this may be gigabytes. Returns -1 when the body ran past the cap,
    ///     which a declared Content-Length cannot rule out — it is whatever the client claimed.
    /// </summary>
    private static async Task<long> CopyToAsync(
        Stream body, string destination, long? cap, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[81920];
        long total = 0;

        await using FileStream file = File.Create(destination);

        while (true)
        {
            int read = await body.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                break;
            }

            total += read;

            if (cap != null && total > cap)
            {
                return -1;
            }

            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        return total;
    }

    private void Discard(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("NarcoNet: could not clear '{Directory}' ({Reason}).", directory, e.Message);
        }
    }

    /// <summary>
    ///     The name reaches us from a client and is used to build a path, so it is treated as hostile:
    ///     a bare file name with a known archive extension, or nothing.
    /// </summary>
    internal static bool TryCleanName(string? name, out string clean)
    {
        clean = string.Empty;

        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        string trimmed = name.Trim();

        if (trimmed != Path.GetFileName(trimmed)
            || trimmed.Contains('/', StringComparison.Ordinal)
            || trimmed.Contains('\\', StringComparison.Ordinal)
            || trimmed.Contains("..", StringComparison.Ordinal)
            || trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return false;
        }

        string extension = Path.GetExtension(trimmed);
        if (!extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".7z", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        clean = trimmed;

        return true;
    }

    private bool HasRoomFor(long bytes, out long free)
    {
        free = 0;

        try
        {
            free = new DriveInfo(Path.GetPathRoot(StagingRoot!) ?? StagingRoot!).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Unknown free space is not a reason to refuse; the write itself will say so.
            return true;
        }

        return free >= bytes + FreeSpaceMargin;
    }

    private static string Bytes(long value) =>
        value >= 1024L * 1024 * 1024
            ? $"{value / 1024.0 / 1024 / 1024:F1} GB"
            : $"{value / 1024.0 / 1024:F1} MB";
}
