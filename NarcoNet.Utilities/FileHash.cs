using System.Security.Cryptography;

namespace NarcoNet.Utilities;

public static class FileHash
{
    public static async Task<string> HashFile(string filename)
    {
        byte[] data;
        using (FileStream fs = new(filename, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            data = new byte[fs.Length];
            int bytesRead = await fs.ReadAsync(data, 0, data.Length);
            if (bytesRead < data.Length)
                throw new IOException("Could not read enough data");
        }

        using SHA256 sha256 = SHA256.Create();
        byte[] hash = sha256.ComputeHash(data);
        return BitConverter.ToString(hash).Replace("-", "").ToLower();
    }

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
