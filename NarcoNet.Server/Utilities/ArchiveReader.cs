using System.IO.Compression;

using SharpCompress.Archives.SevenZip;
using SharpCompress.Readers;

namespace NarcoNet.Server.Utilities;

/// <summary>
///     One entry as the archive declares it. Every number here is the archive's claim, not a fact:
///     sizes are what the header says, and the header was written by whoever built the archive.
/// </summary>
internal sealed record ArchiveEntry(
    string Path,
    long Size,
    long CompressedSize,
    bool IsDirectory,
    bool IsSymlink);

/// <summary>
///     Reads the entry list out of a zip or a 7z without extracting anything.
///
///     Listing is separated from extracting on purpose: every check runs against the listing, so an
///     archive is refused before a single byte of it is written anywhere.
/// </summary>
internal static class ArchiveReader
{
    /// <summary>The Unix file-type bits, and the value meaning "symbolic link".</summary>
    private const int UnixFileTypeMask = 0xF000;

    private const int UnixSymlink = 0xA000;

    /// <summary>Whether the name is one of the formats <see cref="List"/> can open.</summary>
    public static bool IsSupported(string name)
    {
        string extension = System.IO.Path.GetExtension(name);

        return extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".7z", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Every entry, in the order the archive lists them.
    ///
    ///     Throws <see cref="InvalidDataException"/> when the file is not the archive it claims to be,
    ///     which is a refusal, not a crash — callers turn it into a 400.
    /// </summary>
    public static IReadOnlyList<ArchiveEntry> List(string archivePath)
    {
        string extension = System.IO.Path.GetExtension(archivePath);

        return extension.Equals(".7z", StringComparison.OrdinalIgnoreCase)
            ? ListSevenZip(archivePath)
            : ListZip(archivePath);
    }

    /// <summary>
    ///     Walk every file entry once, handing each to <paramref name="visit"/> with a stream over its
    ///     contents.
    ///
    ///     One pass rather than an open-per-entry: a 7z is solid-compressed, so seeking back for each
    ///     file in turn would decompress the whole archive again every time.
    /// </summary>
    public static void ForEachFile(string archivePath, Action<string, Stream> visit)
    {
        string extension = System.IO.Path.GetExtension(archivePath);

        if (extension.Equals(".7z", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = (SevenZipArchive)SevenZipArchive.OpenArchive(archivePath, new ReaderOptions());

            foreach (SevenZipArchiveEntry entry in archive.Entries.Where(e => !e.IsDirectory))
            {
                using Stream stream = entry.OpenEntryStream();
                visit(entry.Key ?? string.Empty, stream);
            }

            return;
        }

        using ZipArchive zip = ZipFile.OpenRead(archivePath);

        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                continue;
            }

            using Stream stream = entry.Open();
            visit(entry.FullName, stream);
        }
    }

    private static List<ArchiveEntry> ListZip(string archivePath)
    {
        using ZipArchive archive = ZipFile.OpenRead(archivePath);

        var entries = new List<ArchiveEntry>(archive.Entries.Count);

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            // A zip written on Unix carries the mode in the top half of ExternalAttributes. A zip
            // written on Windows carries DOS attributes there instead, and no symlink bit — which is
            // why the type bits are checked rather than assumed present.
            int mode = entry.ExternalAttributes >> 16;
            bool symlink = (mode & UnixFileTypeMask) == UnixSymlink;

            // The framework reports a directory as an entry whose name is empty after the last slash.
            bool directory = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');

            entries.Add(new ArchiveEntry(
                entry.FullName, entry.Length, entry.CompressedLength, directory, symlink));
        }

        return entries;
    }

    private static List<ArchiveEntry> ListSevenZip(string archivePath)
    {
        using var archive = (SevenZipArchive)SevenZipArchive.OpenArchive(archivePath, new ReaderOptions());

        var entries = new List<ArchiveEntry>();

        foreach (SevenZipArchiveEntry entry in archive.Entries)
        {
            string path = entry.Key ?? string.Empty;

            // 7z records a link's target rather than its content, so having one is what makes an
            // entry a link. Clearer than reading mode bits back out of the attribute word.
            bool symlink = !string.IsNullOrEmpty(entry.LinkTarget);

            entries.Add(new ArchiveEntry(
                path, entry.Size, entry.CompressedSize, entry.IsDirectory, symlink));
        }

        return entries;
    }
}
