using Microsoft.Extensions.Logging;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Config validation is where a canonical path first meets a real filesystem, so it must resolve
///     through the alias. Before this, a Docker server was told 'SPT_Runtime/user/mods' does not
///     exist and will sync nothing — which was true of /opt/SPT_Runtime and false of the mods it was
///     actually serving from /opt/spt.
/// </summary>
public class ConfigServiceAliasTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-cfg-alias").FullName;
    private readonly CapturingLogger _log = new();

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private string ModDir => Path.Combine(_root, "spt", "user", "mods", "NarcoNet-Server");

    private void Write(string relative)
    {
        string full = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "x");
    }

    private Task<NarcoNetConfig> LoadAsync(string yaml, bool aliased = true)
    {
        Directory.CreateDirectory(ModDir);
        File.WriteAllText(Path.Combine(ModDir, "config.yaml"), yaml);

        ServerPathService paths = aliased ? TestPaths.Aliased(_root) : TestPaths.Stock(_root);
        return new ConfigService(_log, paths).LoadConfigAsync(ModDir);
    }

    [Fact]
    public async Task An_Existing_Aliased_Sync_Path_Does_Not_Warn_That_It_Is_Missing()
    {
        Write("spt/user/mods/TestMod/Alpha.dll");

        await LoadAsync("""
                        syncPaths:
                          - SPT_Runtime/user/mods
                        exclusions: []
                        """);

        Assert.DoesNotContain(_log.Warnings, w => w.Contains("does not exist", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_Genuinely_Missing_Path_Still_Warns()
    {
        // The warning must stay useful — resolving through the alias should not silence it.
        // Nothing was created under spt/user/lostandfound, so it is missing in both spaces.
        await LoadAsync("""
                        syncPaths:
                          - SPT_Runtime/user/lostandfound
                        exclusions: []
                        """);

        Assert.Contains(_log.Warnings, w => w.Contains("does not exist", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_Pre_4_1_Path_Is_Still_Called_Out_On_An_Aliased_Server()
    {
        // The old check required an 'SPT_Runtime' directory on disk, which a Docker server does not
        // have, so this warning never fired exactly where a carried-over 4.0 config is likeliest.
        await LoadAsync("""
                        syncPaths:
                          - SPT/user/mods
                        exclusions: []
                        """);

        Assert.Contains(_log.Warnings, w => w.Contains("pre-4.1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_Config_Carries_The_Mapping_So_Exclusions_Compile_On_Disk()
    {
        NarcoNetConfig config = await LoadAsync("""
                                                syncPaths:
                                                  - SPT_Runtime/user/mods
                                                exclusions:
                                                  - SPT_Runtime/user/profiles
                                                """);

        // Exclusions themselves stay canonical — that is what clients receive.
        Assert.Contains("SPT_Runtime/user/profiles", config.Exclusions);
        // ...while the compiled form matches the path the directory walk produces.
        Assert.Contains(config.CompiledExclusions, r => r.IsMatch("spt/user/profiles/me.json"));
    }

    [Fact]
    public async Task A_Wildcard_First_Segment_Is_Reported_Because_It_Cannot_Be_Mapped()
    {
        // Fail-open: the pattern is left alone, matches nothing under 'spt/', and the profiles it
        // was meant to hold back get served. Exclusions guard profiles, logs and certs, so the
        // admin has to hear about it.
        await LoadAsync("""
                        syncPaths:
                          - BepInEx/plugins
                        exclusions:
                          - SPT_Runtime*/user/profiles
                        """);

        Assert.Contains(_log.Warnings, w => w.Contains("wildcard segment", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("**/*.log")]
    [InlineData("SPT_Runtime/user/**/*.log")]
    [InlineData("BepInEx/plugins/*/logs")]
    public async Task Patterns_That_Map_Cleanly_Are_Not_Reported(string exclusion)
    {
        await LoadAsync($"""
                         syncPaths:
                           - BepInEx/plugins
                         exclusions:
                           - '{exclusion}'
                         """);

        Assert.DoesNotContain(_log.Warnings, w => w.Contains("wildcard segment", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Nothing_Is_Reported_On_An_Unaliased_Server()
    {
        // A stock install has no mapping to fail, so the warning would be noise.
        await LoadAsync("""
                        syncPaths:
                          - BepInEx/plugins
                        exclusions:
                          - SPT_Runtime*/user/profiles
                        """, aliased: false);

        Assert.DoesNotContain(_log.Warnings, w => w.Contains("wildcard segment", StringComparison.Ordinal));
    }

    private sealed class CapturingLogger : ILogger<ConfigService>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }
}
