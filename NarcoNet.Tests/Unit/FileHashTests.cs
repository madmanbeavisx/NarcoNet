using NarcoNet.Utilities;

namespace NarcoNet.Tests.Unit;

public class FileHashTests : IDisposable
{
    private readonly string _tempDir;

    public FileHashTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"FileHashTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, true);
    }

    [Fact]
    public async Task IdenticalFiles_ProduceSameHash()
    {
        byte[] content = "Hello, World!"u8.ToArray();
        string file1 = Path.Combine(_tempDir, "file1.bin");
        string file2 = Path.Combine(_tempDir, "file2.bin");
        await File.WriteAllBytesAsync(file1, content);
        await File.WriteAllBytesAsync(file2, content);

        string hash1 = await FileHash.HashFile(file1);
        string hash2 = await FileHash.HashFile(file2);

        Assert.Equal(hash1, hash2);
    }

    [Fact]
    public async Task FilesDifferingByOneByte_ProduceDifferentHashes()
    {
        byte[] content1 = "Hello, World!"u8.ToArray();
        byte[] content2 = "Hello, World?"u8.ToArray();
        string file1 = Path.Combine(_tempDir, "file1.bin");
        string file2 = Path.Combine(_tempDir, "file2.bin");
        await File.WriteAllBytesAsync(file1, content1);
        await File.WriteAllBytesAsync(file2, content2);

        string hash1 = await FileHash.HashFile(file1);
        string hash2 = await FileHash.HashFile(file2);

        Assert.NotEqual(hash1, hash2);
    }

    [Fact]
    public async Task EmptyFile_ProducesValidHash()
    {
        string file = Path.Combine(_tempDir, "empty.bin");
        await File.WriteAllBytesAsync(file, []);

        string hash = await FileHash.HashFile(file);

        Assert.False(string.IsNullOrEmpty(hash));
        Assert.Matches("^[0-9a-f]+$", hash);
    }

    [Fact]
    public async Task Hash_IsDeterministic()
    {
        byte[] content = new byte[1024];
        new Random(42).NextBytes(content);
        string file = Path.Combine(_tempDir, "deterministic.bin");
        await File.WriteAllBytesAsync(file, content);

        string hash1 = await FileHash.HashFile(file);
        string hash2 = await FileHash.HashFile(file);

        Assert.Equal(hash1, hash2);
    }

    [Fact]
    public async Task Verify_MatchingHash_Accepts()
    {
        string file = Path.Combine(_tempDir, "AnyMod.dll");
        await File.WriteAllTextAsync(file, "the real contents");
        string expected = await FileHash.HashFile(file);

        (bool matches, string actual) = await FileHash.Verify(file, expected);

        Assert.True(matches);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task Verify_DifferentContents_Rejects()
    {
        string file = Path.Combine(_tempDir, "AnyMod.dll");
        await File.WriteAllTextAsync(file, "something else entirely");

        (bool matches, string actual) = await FileHash.Verify(
            file, "0000000000000000000000000000000000000000000000000000000000000000");

        Assert.False(matches);
        Assert.NotEmpty(actual);
    }

    [Fact]
    public async Task Verify_UppercaseHash_StillMatches()
    {
        // The wire format is lowercase, but a hash that differs only in case is the same hash and
        // rejecting it would discard a perfectly good download.
        string file = Path.Combine(_tempDir, "AnyMod.dll");
        await File.WriteAllTextAsync(file, "the real contents");
        string expected = (await FileHash.HashFile(file)).ToUpperInvariant();

        (bool matches, _) = await FileHash.Verify(file, expected);

        Assert.True(matches);
    }

    /// <summary>
    ///     An empty hash means the server could not read the file. Treating it as a mismatch would
    ///     make the file impossible to download at all.
    /// </summary>
    [Fact]
    public async Task Verify_NoAdvertisedHash_Accepts()
    {
        string file = Path.Combine(_tempDir, "AnyMod.dll");
        await File.WriteAllTextAsync(file, "whatever arrived");

        (bool matches, string actual) = await FileHash.Verify(file, "");

        Assert.True(matches);
        Assert.Empty(actual);
    }

    [Fact]
    public async Task Verify_NoAdvertisedHash_DoesNotEvenReadTheFile()
    {
        (bool matches, _) = await FileHash.Verify(Path.Combine(_tempDir, "not-there.dll"), "");

        Assert.True(matches);
    }

    /// <summary>
    ///     Pins the output against a value computed elsewhere. Streaming the file changed how the
    ///     digest is fed, and the one thing that must not change is what comes out: every install
    ///     already holds hashes recorded by the previous implementation.
    /// </summary>
    [Theory]
    [InlineData("", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")]
    [InlineData("Hello, World!", "dffd6021bb2bd5b0af676290809ec3a53191dd81c7f70a4b28688a362182986f")]
    [InlineData("abc", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
    public async Task HashFile_MatchesKnownDigest(string contents, string expected)
    {
        string file = Path.Combine(_tempDir, "known.bin");
        await File.WriteAllBytesAsync(file, System.Text.Encoding.UTF8.GetBytes(contents));

        Assert.Equal(expected, await FileHash.HashFile(file));
    }

    /// <summary>
    ///     Bigger than one read, so the loop runs more than once. The previous implementation
    ///     assumed a single read returned the whole file.
    /// </summary>
    [Theory]
    [InlineData(81919)]
    [InlineData(81920)]
    [InlineData(81921)]
    [InlineData(300000)]
    public async Task HashFile_SpanningSeveralReads_MatchesTheSameContentInOneGo(int size)
    {
        byte[] contents = new byte[size];
        for (int i = 0; i < size; i++)
            contents[i] = (byte)(i % 251);

        string file = Path.Combine(_tempDir, $"large_{size}.bin");
        await File.WriteAllBytesAsync(file, contents);

        using var sha256 = System.Security.Cryptography.SHA256.Create();
        string expected = BitConverter.ToString(sha256.ComputeHash(contents))
            .Replace("-", string.Empty).ToLowerInvariant();

        Assert.Equal(expected, await FileHash.HashFile(file));
    }

    [Fact]
    public async Task HashFile_EmptyFile_HashesRatherThanThrowing()
    {
        string file = Path.Combine(_tempDir, "empty.bin");
        await File.WriteAllBytesAsync(file, []);

        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", await FileHash.HashFile(file));
    }

    [Fact]
    public async Task HashFile_DoesNotLockOtherReaders()
    {
        // The server hashes files a running game may also have open.
        string file = Path.Combine(_tempDir, "shared.bin");
        await File.WriteAllTextAsync(file, "contents");

        using FileStream reader = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        Assert.NotEmpty(await FileHash.HashFile(file));
    }
}
