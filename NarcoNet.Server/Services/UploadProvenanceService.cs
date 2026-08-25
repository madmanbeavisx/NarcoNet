using System.Text.Json;

using JetBrains.Annotations;

using Microsoft.Extensions.Logging;

using NarcoNet.Server.Utilities;

using SPTarkov.DI.Annotations;

namespace NarcoNet.Server.Services;

/// <summary>
///     Remembers which mod installed each file, for everything that came through an upload.
///
///     Every file, not only the ones that are hard to place. Inference from where a file sits is
///     right most of the time and wrong in ways that mislead: a SAIN preset addon drops JSON into
///     SAIN's own folder, and a list built from folders would tell an admin SAIN shipped them.
///     Knowing beats guessing, and measured at twenty thousand entries the record costs about a
///     megabyte and a millisecond to reconcile, so there is nothing to be bought by recording less.
///
///     Where it speaks it is believed; where it is silent the inventory falls back to inference and
///     says so. It is reconciled on every read, because an admin deleting or moving files by hand
///     never goes through NarcoNet.
/// </summary>
[Injectable(InjectionType = InjectionType.Singleton)]
[UsedImplicitly]
public class UploadProvenanceService(ILogger<UploadProvenanceService> logger)
{
    internal const string FileName = "provenance.json";

    private readonly Lock _gate = new();

    private Dictionary<string, string> _owners = new(StringComparer.OrdinalIgnoreCase);
    private bool _loaded;

    /// <summary>Set at startup, alongside the other things that live in the data folder.</summary>
    internal string? RecordPath { get; set; }

    /// <summary>
    ///     Note what an upload installed.
    ///
    ///     The owner is the mod the archive turned out to contain, not the archive's file name:
    ///     "DynamicMaps" rather than "DynamicMaps-1.4.zip". An archive holding no identifiable mod
    ///     falls back to its name without the extension, which at least says where the files came
    ///     from.
    /// </summary>
    internal void RecordUpload(IReadOnlyList<string> installed, string archiveName, Func<string, string> toDisk)
    {
        if (installed.Count == 0)
        {
            return;
        }

        string owner = OwnerOf(installed, archiveName, toDisk);

        lock (_gate)
        {
            Load();

            foreach (string path in installed)
            {
                // An archive installing over another's files takes them on.
                _owners[path] = owner;
            }

            Save();
        }

        logger.LogDebug("NarcoNet: noted {Count} file(s) as belonging to '{Owner}'.", installed.Count, owner);
    }

    /// <summary>
    ///     What owns this file, if anything remembers.
    ///
    ///     <paramref name="exists"/> reconciles the record against the filesystem first: an admin who
    ///     deletes a mod by hand, moves files about, or unzips a newer version over an old one leaves
    ///     entries pointing at nothing, and those are dropped rather than answered with.
    /// </summary>
    internal Func<string, string?> Reader(Func<string, bool> exists)
    {
        lock (_gate)
        {
            Load();
            Reconcile(exists);
        }

        return path =>
        {
            lock (_gate)
            {
                return _owners.GetValueOrDefault(path);
            }
        };
    }

    /// <summary>Drop what is no longer there, and only rewrite when something actually went.</summary>
    private void Reconcile(Func<string, bool> exists)
    {
        List<string> gone = [.. _owners.Keys.Where(path => !exists(path))];

        if (gone.Count == 0)
        {
            return;
        }

        foreach (string path in gone)
        {
            _owners.Remove(path);
        }

        logger.LogDebug("NarcoNet: forgot {Count} recorded file(s) that are no longer on disk.", gone.Count);

        Save();
    }

    /// <summary>
    ///     The name of the mod this archive installed, when the archive holds one that says so — an
    ///     assembly declaring a plugin, or a package naming itself.
    ///
    ///     Only a self-declared name is trusted. Naming an archive after the folder its files landed
    ///     in is how a preset pack ends up called "SAIN": it writes only into SAIN's folder and owns
    ///     none of it. An archive with nothing to declare is named after itself, which at least says
    ///     where the files came from and never claims to be something else.
    /// </summary>
    private static string OwnerOf(IReadOnlyList<string> installed, string archiveName, Func<string, string> toDisk)
    {
        InstalledMod? declared = ModInventory
            .Build([.. installed.Select(path => new ModFileEntry(path, 0))], toDisk)
            .FirstOrDefault(mod => mod.Version != null);

        return declared?.Name ?? Path.GetFileNameWithoutExtension(archiveName);
    }

    private void Load()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;

        if (RecordPath == null || !File.Exists(RecordPath))
        {
            return;
        }

        try
        {
            Dictionary<string, string>? stored =
                JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(RecordPath));

            _owners = stored == null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(stored, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // A hint that cannot be read is a hint nobody had. Losing it costs some stray files their
            // grouping until the next upload, which is not worth failing a request over.
            logger.LogWarning("NarcoNet: could not read '{Path}' ({Reason}). Carrying on without it.",
                RecordPath, e.Message);
        }
    }

    private void Save()
    {
        if (RecordPath == null)
        {
            return;
        }

        try
        {
            string? directory = Path.GetDirectoryName(RecordPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // Written beside and moved over, so a kill mid-write leaves the old record rather than
            // half of a new one.
            string temporary = RecordPath + NarcoNet.Utilities.NarcoNetConstants.PartExtension;
            File.WriteAllText(temporary, JsonSerializer.Serialize(_owners, JsonOptions));
            File.Move(temporary, RecordPath, overwrite: true);

            CreatedFileAccess.Apply(RecordPath, logger);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("NarcoNet: could not write '{Path}' ({Reason}).", RecordPath, e.Message);
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
}
