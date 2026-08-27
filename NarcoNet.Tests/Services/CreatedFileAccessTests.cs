using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Services;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Files NarcoNet creates have to be reachable by the person administering the server, who in a
///     container is not the user the server runs as. .NET's defaults (0644 files, 0755 directories)
///     lock out even an admin who shares a group with the server process, which is the usual way of
///     arranging shared access to a volume.
/// </summary>
public class CreatedFileAccessTests : IDisposable
{
    private readonly ConfigService _configService = new(NullLogger<ConfigService>.Instance, TestPaths.FromCurrentDirectory());
    private readonly string _dir = Directory.CreateTempSubdirectory("narconet-access").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    /// <summary>Unix permissions only exist where NarcoNet needs to widen them.</summary>
    private static bool Unix => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static bool GroupCanWrite(string path) =>
        File.GetUnixFileMode(path).HasFlag(UnixFileMode.GroupWrite);

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task A_Generated_Config_Is_Group_Writable()
    {
        if (!Unix) return;   // xUnit 2 has no conditional skip; this suite runs on Linux anyway

        await _configService.LoadConfigAsync(_dir);

        string config = Path.Combine(_dir, "config.yaml");
        Assert.True(File.Exists(config));
        Assert.True(GroupCanWrite(config),
            "an admin sharing the server's group must be able to edit the config it generated");
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task A_Config_Backup_Is_Group_Writable()
    {
        if (!Unix) return;   // xUnit 2 has no conditional skip; this suite runs on Linux anyway

        // A config with no profiles section gets one appended, which produces a backup.
        TestMigrations.AlreadyApplied(_dir);
        await File.WriteAllTextAsync(Path.Combine(_dir, "config.yaml"), """
                                                                        syncPaths:
                                                                          - BepInEx/plugins
                                                                        """);
        await _configService.LoadConfigAsync(_dir);

        string backup = Assert.Single(Directory.GetFiles(_dir, "config.yaml.*.bak"));
        Assert.True(GroupCanWrite(backup));
    }
}
