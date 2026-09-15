using System.Security.Cryptography;

namespace NarcoNet.Utilities;

public static class FileHash
{
    /// <summary>
    ///     Read size, also the FileStream buffer. Same 80 KB the download loop uses.
    /// </summary>
    private const int BufferSize = 81920;

    /// <summary>
    ///     Lowercase hex SHA-256 of the whole file.
    ///
    ///     Streamed rather than read into one array. The whole file used to be loaded at once, which
    ///     meant a mod bundle over 2 GB threw <see cref="OverflowException"/> on the allocation
    ///     alone, and the server — which hashes with <c>Parallel.ForEachAsync</c> — held one full
    ///     copy per core while it worked. It also assumed a single read returns the whole file,
    ///     which nothing guarantees.
    /// </summary>
    public static async Task<string> HashFile(string filename)
    {
        using IncrementalHash hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[BufferSize];

        // useAsync: the reads are genuinely asynchronous rather than a thread-pool thread parked on
        // a blocking call, which matters when a few hundred files are hashed at once.
        //
        // FileShare.ReadWrite | Delete: a mod holding its own file open for writing — a SQLite
        // database, a log — is otherwise unreadable on Windows for as long as that mod runs.
        using (FileStream stream = new(LongPath.ForOpen(filename), FileMode.Open, FileAccess.Read,
                   FileShare.ReadWrite | FileShare.Delete, BufferSize, useAsync: true))
        {
            int read;
            while ((read = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
            {
                hasher.AppendData(buffer, 0, read);
            }
        }

        return ToHex(hasher.GetHashAndReset());
    }

    private static string ToHex(byte[] hash) =>
        BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();

    /// <summary>
    ///     Does the file on disk match the hash it was advertised under?
    ///
    ///     An empty <paramref name="expectedHash"/> passes. The contract defines it as "the server
    ///     could not read this file", so there is nothing to compare against — and treating it as a
    ///     mismatch would make the file impossible to download at all, forever. It looks like a
    ///     missing check and is not one.
    /// </summary>
    /// <returns>Whether it matched, and what the file actually hashes to (empty when unchecked).</returns>
    public static async Task<(bool Matches, string Actual)> Verify(string filename, string expectedHash)
    {
        if (string.IsNullOrEmpty(expectedHash))
        {
            return (true, string.Empty);
        }

        string actual = await HashFile(filename);

        return (string.Equals(actual, expectedHash, StringComparison.OrdinalIgnoreCase), actual);
    }
}
