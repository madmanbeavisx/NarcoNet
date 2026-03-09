using System.Diagnostics.CodeAnalysis;

namespace NarcoNet.Utilities;

[SuppressMessage("ReSharper", "ClassNeverInstantiated.Global")]
public class ImoHash
{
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

    private static async Task<string> HashFileObject(Stream fs)
    {
        long size = fs.Length;

        byte[] data = new byte[(int)size];
        fs.Seek(0, SeekOrigin.Begin);
        int bytesRead = await fs.ReadAsync(data, 0, (int)size);
        fs.Close(); // Close early to try and avoid conflicts with other mods

        if (bytesRead < size)
            throw new IOException("Could not read enough data");

        byte[] hashTmp = MetroHash128.Hash(data);

        PutUvarint(hashTmp, (ulong)size);

        return BitConverter.ToString(hashTmp).Replace("-", "").ToLower();
    }

    public static async Task<string> HashFile(string filename)
    {
        using FileStream fs = new(filename, FileMode.Open, FileAccess.Read, FileShare.Read);
        return await HashFileObject(fs);
    }
}
