using Microsoft.Extensions.Logging;

using NarcoNet.Server.Generated;
using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>Following settings.yaml while the server runs.</summary>
public sealed class SettingsFileTests : IDisposable
{
    private const string One = "everyone:\n  a.cfg: { S: { K: { value: 1, rule: locked } } }\n";
    private const string Two = "everyone:\n  a.cfg: { S: { K: { value: 22, rule: locked } } }\n";

    private readonly string _root = Directory.CreateTempSubdirectory("narconet-settings-file").FullName;
    private readonly CapturingLogger<SettingsFile> _log = new();
    private readonly ServerPathService _paths;
    private readonly SettingsFile _file;
    private DateTime _time = DateTime.UtcNow.AddHours(-1);

    public SettingsFileTests()
    {
        _paths = TestPaths.Stock(_root);
        _file = new SettingsFile(_log, _paths);
        Directory.CreateDirectory(_paths.ModFolder);
    }

    public void Dispose() => Directory.Delete(_root, true);

    private string FilePath => Path.Combine(_paths.ModFolder, SettingsFile.FileName);

    private void Write(string text)
    {
        File.WriteAllText(FilePath, text);
        File.SetLastWriteTimeUtc(FilePath, _time = _time.AddSeconds(5));
    }

    private string? Value() => _file.Current(["admin"])?.For(null).Settings.SingleOrDefault()?.Value;

    [Fact]
    public void Without_The_File_There_Are_No_Rules()
    {
        Assert.Empty(_file.Current([])!.For(null).Settings);
        Assert.Empty(_log.Lines);
    }

    [Fact]
    public void Follows_A_Change()
    {
        Write(One);
        Assert.Equal("1", Value());
        Write(Two);
        Assert.Equal("22", Value());
        File.Delete(FilePath);
        Assert.NotNull(_file.Current([]));
        Assert.Null(Value());
    }

    [Theory]
    [InlineData("everyone:\n  a.cfg: { S: { K: { value: 22, rule: lock } } }")]
    [InlineData("everyone:\n  a.cfg: { S: { K: { val")]
    [InlineData("")]
    public void A_Mistake_Keeps_The_Last_Good_Rules(string mistake)
    {
        Write(One);
        Assert.Equal("1", Value());

        Write(mistake);
        Assert.Equal("1", Value());
        Assert.Equal("1", Value());
        Assert.Single(_log.Lines);

        Write(mistake);
        Assert.Equal("1", Value());
        Assert.Equal(2, _log.Lines.Count);

        Write(Two);
        Assert.Equal("22", Value());
    }

    [Fact]
    public void A_File_In_Use_Keeps_The_Last_Good_Rules()
    {
        Write(One);
        Assert.Equal("1", Value());
        Write(Two);
        using (new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal("1", Value());
        }

        Assert.Equal("22", Value());
    }

    [Fact]
    public void Never_Readable_Gives_Null()
    {
        Write("everyone: {");
        Assert.Null(_file.Current([]));
        Assert.Null(_file.Current([]));
        Assert.Single(_log.Lines);
    }

    [Fact]
    public void An_Unknown_Group_Is_Logged_Once()
    {
        Write(One + "testers:\n  b.cfg: { f12: hidden }\n");
        Assert.Equal("1", Value());
        Assert.Equal("1", Value());
        Assert.Contains("testers", Assert.Single(_log.Lines));
    }

    [Fact]
    public async Task Settings_Yaml_Is_Never_Served()
    {
        Write(One);
        const string path = "SPT_Runtime/user/mods/NarcoNet-Server/" + SettingsFile.FileName;
        File.WriteAllText(Path.Combine(_paths.ModFolder, "other.txt"), "content");
        TestListener built = TestListener.Build(
            paths: _paths,
            syncPaths: [new SyncPath("SPT_Runtime/user/mods")],
            exclusions: [path],
            profiles: new Dictionary<string, ProfileOverride>(StringComparer.OrdinalIgnoreCase)
            {
                ["mirror"] = new() { ExclusionsToRemove = [path] },
            });

        string hashes = (await built.GetAsync(NarcoNetRoutes.GetHashes, profile: "mirror")).Body;
        Assert.Contains("other.txt", hashes);
        Assert.DoesNotContain(SettingsFile.FileName, hashes);
        Assert.NotEqual(200, (await built.GetAsync(NarcoNetRoutes.FetchFile + path, profile: "mirror")).Status);
    }
}

/// <summary>Keeps what was logged.</summary>
internal sealed class CapturingLogger<T> : ILogger<T>
{
    public List<string> Lines { get; } = [];
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? e, Func<TState, Exception?, string> format) =>
        Lines.Add(format(state, e));
}
