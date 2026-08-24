using Microsoft.Extensions.Logging;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     The key gates writing code into the game root, which every client then downloads and runs, so
///     the interesting cases are all about it not existing when it should not and not leaking when it
///     does.
/// </summary>
public class UploadKeyTests : IDisposable
{
    private readonly string _modPath = Directory.CreateTempSubdirectory("narconet-uploadkey").FullName;
    private readonly CapturingLogger _log = new();

    private string KeyPath => Path.Combine(_modPath, NarcoNetConstants.ServerDataDirectoryName, UploadKeyService.FileName);

    public void Dispose()
    {
        try { Directory.Delete(_modPath, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private UploadKeyService Initialize(bool enabled)
    {
        var service = new UploadKeyService(_log);
        service.Initialize(_modPath, new UploadSettings(enabled, 0));

        return service;
    }

    private string StoredKey() => File.ReadAllText(KeyPath).Trim();

    [Fact]
    public void No_Key_Exists_While_Upload_Is_Off()
    {
        UploadKeyService service = Initialize(enabled: false);

        Assert.False(service.Enabled);
        Assert.False(File.Exists(KeyPath));
    }

    [Fact]
    public void Turning_It_On_Mints_A_Key()
    {
        UploadKeyService service = Initialize(enabled: true);

        Assert.True(service.Enabled);
        Assert.True(File.Exists(KeyPath));
        Assert.True(service.Matches(StoredKey()));
    }

    [Fact]
    public void The_Key_Survives_A_Restart()
    {
        Initialize(enabled: true);
        string first = StoredKey();

        Initialize(enabled: true);

        Assert.Equal(first, StoredKey());
    }

    [Fact]
    public void Deleting_The_File_Mints_Another()
    {
        // The whole rotation story: no command, just delete it.
        Initialize(enabled: true);
        string first = StoredKey();

        File.Delete(KeyPath);
        UploadKeyService second = Initialize(enabled: true);

        Assert.NotEqual(first, StoredKey());
        Assert.False(second.Matches(first));
        Assert.True(second.Matches(StoredKey()));
    }

    [Fact]
    public void An_Emptied_File_Is_Treated_As_Absent()
    {
        Initialize(enabled: true);
        string first = StoredKey();

        File.WriteAllText(KeyPath, "   \n");
        Initialize(enabled: true);

        Assert.NotEqual(first, StoredKey());
        Assert.NotEmpty(StoredKey());
    }

    [Fact]
    public void The_Key_Is_Printed_Once_When_It_Is_Created_And_Never_Again()
    {
        // The admin has no other way to learn it. Every later start only points at the file, because
        // server logs get pasted into help threads.
        Initialize(enabled: true);
        string key = StoredKey();

        Assert.Contains(_log.Messages, m => m.Contains(key, StringComparison.Ordinal));

        _log.Messages.Clear();
        Initialize(enabled: true);

        Assert.DoesNotContain(_log.Messages, m => m.Contains(key, StringComparison.Ordinal));
        Assert.Contains(_log.Messages, m => m.Contains(UploadKeyService.FileName, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-the-key")]
    public void A_Wrong_Key_Does_Not_Match(string? presented)
    {
        Assert.False(Initialize(enabled: true).Matches(presented));
    }

    [Fact]
    public void Nothing_Matches_While_Upload_Is_Off()
    {
        // Including the key a previous run left on disk: the config decides, not the file.
        Initialize(enabled: true);
        string key = StoredKey();

        Assert.False(Initialize(enabled: false).Matches(key));
    }

    [Fact]
    public void The_Key_Is_Long_Enough_To_Be_Worth_Nothing_To_Guess()
    {
        Initialize(enabled: true);

        // 32 random bytes, base64url, unpadded.
        Assert.Equal(43, StoredKey().Length);
        Assert.DoesNotContain('+', StoredKey());
        Assert.DoesNotContain('/', StoredKey());
        Assert.DoesNotContain('=', StoredKey());
    }

    [Fact]
    public void Two_Servers_Do_Not_Share_A_Key()
    {
        Initialize(enabled: true);
        string mine = StoredKey();

        string other = Directory.CreateTempSubdirectory("narconet-uploadkey-other").FullName;
        try
        {
            var service = new UploadKeyService(_log);
            service.Initialize(other, new UploadSettings(true, 0));

            Assert.False(service.Matches(mine));
        }
        finally
        {
            try { Directory.Delete(other, true); } catch (IOException) { /* best effort */ }
        }
    }

    [Fact]
    public void The_Key_File_Is_Not_Readable_By_Everyone()
    {
        // Windows has no mode to check; the inherited ACL is what an admin expects there.
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return;
        }

        Initialize(enabled: true);

        UnixFileMode mode = File.GetUnixFileMode(KeyPath);

        // The admin reaches it through the shared group; nobody else on the host does.
        Assert.Equal(UnixFileMode.None, mode & UnixFileMode.OtherRead);
        Assert.Equal(UnixFileMode.None, mode & UnixFileMode.OtherWrite);
        Assert.NotEqual(UnixFileMode.None, mode & UnixFileMode.GroupRead);
    }

    private sealed class CapturingLogger : ILogger<UploadKeyService>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }
}
