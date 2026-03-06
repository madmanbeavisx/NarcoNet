using System.Diagnostics.CodeAnalysis;

namespace NarcoNet.Utilities;

[SuppressMessage("ReSharper", "ClassNeverInstantiated.Global")]
public class ImoHash
{
    private const long SampleThreshold = 10 * 1024 * 1024;
    private const int SampleSize = 32 * 1024;

    private static void PutUvarint(byte[] buf, ulong x)
    {
        int i = 0;
        while (x >= 0x80)
        {
            buf[i] = (byte)(x & 0xff | 0x80);
            x >>= 7;
            i++;
        }

        buf[i] = (byte)(x & 0xff);
    }

    private static async Task<byte[]> ReadChunk(Stream fs, long position, int length)
    {
        byte[] buffer = new byte[length];
        fs.Seek(position, SeekOrigin.Begin);
        int bytesRead = await fs.ReadAsync(buffer, 0, length);
        return bytesRead < length ? throw new IOException("Could not read enough data") : buffer;
    }

    private static async Task<string> HashFileObject(Stream fs, long sampleThreshold = SampleThreshold,
        int sampleSize = SampleSize)
    {
        long size = fs.Length;

        byte[] data;

        if (size < sampleThreshold || sampleSize < 1 || size < 4 * sampleSize)
        {
            data = await ReadChunk(fs, 0, (int)size);
            fs.Close(); // Close early to try and avoid conflicts with other mods
        }
        else
        {
            byte[] start = await ReadChunk(fs, 0, sampleSize);
            byte[] middle = await ReadChunk(fs, size / 2, sampleSize);
            byte[] end = await ReadChunk(fs, size - sampleSize, sampleSize);
            fs.Close(); // Close early to try and avoid conflicts with other mods
            data = [.. start, .. middle, .. end];
        }

        byte[] hashTmp = MetroHash128.Hash(data);

        PutUvarint(hashTmp, (ulong)size);

        return BitConverter.ToString(hashTmp).Replace("-", "").ToLower();
    }

    public static async Task<string> HashFile(string filename, long sampleThreshold = SampleThreshold,
        int sampleSize = SampleSize)
    {
        using FileStream fs = new(filename, FileMode.Open, FileAccess.Read, FileShare.Read);
        return await HashFileObject(fs, sampleThreshold, sampleSize);
    }
}
