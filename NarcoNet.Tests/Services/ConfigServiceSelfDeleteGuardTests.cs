using Microsoft.Extensions.Logging;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     NarcoNet's own plugin folder sits inside BepInEx/plugins, so it is a sync candidate like any
///     other mod. If it is neither excluded nor present on the server, every client sees its own
///     NarcoNet as deleted server-side and removes it — and NarcoNet is what does the syncing, so
///     nothing puts it back. The full-wipe guard does not help: it only fires when a sync path is
///     advertised as completely empty, which BepInEx/plugins never is.
///
///     A server with no copy of the plugin never meant to send "delete yours", so NarcoNet excludes
///     the folder itself and says so.
/// </summary>
public class ConfigServiceSelfDeleteGuardTests : IDisposable
{
    private const string PluginDir = "BepInEx/plugins/MadManBeavis-NarcoNet";
    private const string ProbeFile = PluginDir + "/NarcoNet.dll";

    private readonly string _root = Directory.CreateTempSubdirectory("narconet-selfdelete").FullName;
    private readonly CapturingLogger _log = new();

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private string ModDir => Path.Combine(_root, "SPT_Runtime", "user", "mods", "NarcoNet-Server");

    private void ServerHoldsThePlugin()
    {
        string dir = Path.Combine(_root, "BepInEx", "plugins", "MadManBeavis-NarcoNet");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "NarcoNet.dll"), "the plugin the server distributes");
    }

    private void ServerHoldsAnEmptyPluginFolder() =>
        Directory.CreateDirectory(Path.Combine(_root, "BepInEx", "plugins", "MadManBeavis-NarcoNet"));

    private async Task<NarcoNetConfig> LoadAsync(string yaml)
    {
        Directory.CreateDirectory(ModDir);
        await File.WriteAllTextAsync(Path.Combine(ModDir, "config.yaml"), yaml);

        return await new ConfigService(_log, TestPaths.Stock(_root)).LoadConfigAsync(ModDir);
    }

    private static string Config(string exclusions, string syncPaths = "  - BepInEx/plugins", string profiles = "") =>
        $"""
         syncPaths:
         {syncPaths}
         exclusions:
         {exclusions}
         {profiles}
         """;

    /// <summary>What the client is told to skip, which is also what it skips in its own local scan.</summary>
    private static bool Protects(NarcoNetConfig config) =>
        config.Exclusions.Any(pattern => Glob.CreateNoEnd(pattern).IsMatch(ProbeFile));

    private bool Announced =>
        _log.Warnings.Any(w => w.Contains("could not sync again", StringComparison.Ordinal));

    [Fact]
    public async Task An_Unprotected_Config_Is_Protected_Anyway()
    {
        NarcoNetConfig config = await LoadAsync(Config("  - '**/*.log'"));

        Assert.True(Protects(config), "the plugin folder must end up excluded even though the config did not say so");
        Assert.True(Announced, "silently changing what is synced would be worse than the problem");
    }

    [Fact]
    public async Task The_Shipped_Exclusion_Needs_No_Help_And_Says_Nothing()
    {
        NarcoNetConfig config = await LoadAsync(Config($"  - {PluginDir}"));

        Assert.True(Protects(config));
        Assert.False(Announced, "a config that already protects itself should hear nothing");
    }

    [Theory]
    // The trailing-slash spelling matches the files inside but not the bare directory, so testing
    // the folder itself would wrongly call this unprotected and add a redundant entry.
    [InlineData("BepInEx/plugins/MadManBeavis-NarcoNet/")]
    [InlineData("BepInEx/plugins/MadManBeavis-NarcoNet")]
    [InlineData("BepInEx/plugins/madmanbeavis-narconet")]
    [InlineData("BepInEx/plugins/MadManBeavis-NarcoNet/**")]
    [InlineData("**/MadManBeavis-NarcoNet/**")]
    public async Task Any_Spelling_That_Already_Protects_It_Is_Left_Alone(string exclusion)
    {
        // Quoted because a YAML scalar starting with '*' is an alias reference, not a string.
        NarcoNetConfig config = await LoadAsync(Config($"  - '{exclusion}'"));

        Assert.True(Protects(config));
        Assert.False(Announced);
        Assert.DoesNotContain(PluginDir, config.Exclusions.Where(e => e != exclusion));
    }

    [Fact]
    public async Task A_Server_That_Holds_The_Plugin_May_Distribute_It()
    {
        // Pushing NarcoNet updates from the server is supported; it is only the missing copy that
        // turns into a wipe. Nothing is added, so the folder syncs.
        ServerHoldsThePlugin();

        NarcoNetConfig config = await LoadAsync(Config("  - '**/*.log'"));

        Assert.False(Protects(config));
        Assert.False(Announced);
    }

    private void ServerHoldsThePatcher()
    {
        string file = Path.Combine(_root, NarcoNetConstants.PatcherFile);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "the patcher the server distributes");
    }

    private static bool Protects(NarcoNetConfig config, string file, string? profile = null) =>
        ProfileResolver.Resolve(profile, new PlayerIdentity(null, false), config).Exclusions
            .Any(pattern => Glob.CreateNoEnd(pattern).IsMatch(file));

    private const string BothSynced = "  - BepInEx/plugins\n  - BepInEx/patchers";

    [Fact]
    public async Task Excluding_The_Plugin_Excludes_The_Patcher()
    {
        ServerHoldsThePlugin();
        ServerHoldsThePatcher();

        NarcoNetConfig config = await LoadAsync(Config($"  - {PluginDir}", BothSynced));

        Assert.True(Protects(config, NarcoNetConstants.PatcherFile), "a new patcher does not fit an old plugin");
    }

    [Fact]
    public async Task A_Profile_That_Excludes_The_Plugin_Excludes_The_Patcher()
    {
        ServerHoldsThePlugin();
        ServerHoldsThePatcher();
        string profiles = $"""
                           profiles:
                             other:
                               exclusions:
                                 add:
                                   - {PluginDir}
                           """;

        NarcoNetConfig config = await LoadAsync(Config("  - '**/*.log'", BothSynced, profiles));

        Assert.True(Protects(config, NarcoNetConstants.PatcherFile, "other"));
        Assert.False(Protects(config, NarcoNetConstants.PatcherFile));
    }

    [Fact]
    public async Task A_Profile_That_Is_Given_The_Plugin_Is_Given_The_Patcher()
    {
        ServerHoldsThePlugin();
        ServerHoldsThePatcher();
        string profiles = $"""
                           profiles:
                             other:
                               exclusions:
                                 remove:
                                   - {PluginDir}
                           """;

        NarcoNetConfig config = await LoadAsync(Config($"  - {PluginDir}", BothSynced, profiles));

        Assert.False(Protects(config, NarcoNetConstants.PatcherFile, "other"));
    }

    [Fact]
    public async Task A_Config_From_Before_The_Patcher_Never_Deletes_It()
    {
        NarcoNetConfig config = await LoadAsync(Config($"  - {PluginDir}", BothSynced));

        Assert.True(Protects(config, NarcoNetConstants.PatcherFile));
        Assert.False(Announced, "nothing is wrong with that config");
    }

    [Fact]
    public async Task A_Server_With_The_Plugin_But_No_Patcher_Leaves_The_Players_Patcher()
    {
        ServerHoldsThePlugin();

        NarcoNetConfig config = await LoadAsync(Config("  - '**/*.log'", BothSynced));

        Assert.True(Protects(config, NarcoNetConstants.PatcherFile));
        Assert.False(Protects(config, ProbeFile));
        Assert.Single(_log.Warnings, warning => warning.Contains(NarcoNetConstants.PatcherPath));
    }

    [Fact]
    public async Task A_Server_With_Both_May_Distribute_Both()
    {
        ServerHoldsThePlugin();
        ServerHoldsThePatcher();

        NarcoNetConfig config = await LoadAsync(Config("  - '**/*.log'", BothSynced));

        Assert.False(Protects(config, NarcoNetConstants.PatcherFile));
        Assert.False(Protects(config, ProbeFile));
        Assert.DoesNotContain(_log.Warnings, warning => warning.Contains(NarcoNetConstants.PatcherPath));
    }

    [Fact]
    public async Task An_Empty_Plugin_Folder_On_The_Server_Is_Not_A_Copy()
    {
        // An empty folder advertises no files, so clients delete their copy exactly as if it were
        // missing. Existence alone is not enough.
        ServerHoldsAnEmptyPluginFolder();

        NarcoNetConfig config = await LoadAsync(Config("  - '**/*.log'"));

        Assert.True(Protects(config));
        Assert.True(Announced);
    }

    [Fact]
    public async Task A_Config_That_Does_Not_Sync_Plugins_Is_Left_Alone()
    {
        // Nothing covers the plugin folder, so there is no hazard and no reason to touch the list.
        NarcoNetConfig config = await LoadAsync(Config("  - '**/*.log'", syncPaths: "  - BepInEx/patchers"));

        Assert.False(Protects(config));
        Assert.False(Announced);
    }

    [Fact]
    public async Task A_Disabled_Sync_Path_Is_Still_A_Hazard()
    {
        // It used not to be, because a disabled path was dropped before it reached any client. Now
        // it is advertised so a player can switch it on — and the moment one does, a server holding
        // no copy of the plugin is telling them to delete their NarcoNet.
        string syncPaths = """
                             - name: "Plugins"
                               path: BepInEx/plugins
                               enabled: false
                           """;

        NarcoNetConfig config = await LoadAsync(Config("  - '**/*.log'", syncPaths));

        Assert.True(Protects(config));
    }

    [Fact]
    public async Task An_Enforced_But_Disabled_Sync_Path_Is_Still_A_Hazard()
    {
        // Enforced paths are served whether or not 'enabled' is set, which is how they reach a
        // client that opted out.
        string syncPaths = """
                             - name: "Plugins"
                               path: BepInEx/plugins
                               enabled: false
                               enforced: true
                           """;

        NarcoNetConfig config = await LoadAsync(Config("  - '**/*.log'", syncPaths));

        Assert.True(Protects(config));
    }

    [Fact]
    public async Task A_Profile_Cannot_Remove_The_Protection()
    {
        // The likelier route to the same wipe: an admin trimming a headless profile has no reason to
        // connect it with deleting NarcoNet everywhere.
        string profiles = $"""
                           profiles:
                             headless:
                               exclusions:
                                 remove:
                                   - {PluginDir}
                           """;

        NarcoNetConfig config = await LoadAsync(Config($"  - {PluginDir}", profiles: profiles));

        ResolvedProfile resolved = ProfileResolver.Resolve(
            "headless", config.SyncPaths, config.Exclusions, config.Profiles);

        Assert.Contains(resolved.Exclusions, pattern => Glob.CreateNoEnd(pattern).IsMatch(ProbeFile));
        Assert.True(Announced);
    }

    [Fact]
    public async Task A_Profile_Removing_A_Differently_Spelled_Exclusion_Is_Also_Stopped()
    {
        // The removal is matched by what it would stop protecting, not by the string the base list
        // happens to use.
        string profiles = """
                          profiles:
                            headless:
                              exclusions:
                                remove:
                                  - '**/MadManBeavis-NarcoNet/**'
                          """;

        NarcoNetConfig config = await LoadAsync(
            Config("  - '**/MadManBeavis-NarcoNet/**'", profiles: profiles));

        ResolvedProfile resolved = ProfileResolver.Resolve(
            "headless", config.SyncPaths, config.Exclusions, config.Profiles);

        Assert.Contains(resolved.Exclusions, pattern => Glob.CreateNoEnd(pattern).IsMatch(ProbeFile));
    }

    [Fact]
    public async Task A_Profile_May_Remove_The_Protection_When_The_Server_Holds_The_Plugin()
    {
        ServerHoldsThePlugin();

        string profiles = $"""
                           profiles:
                             headless:
                               exclusions:
                                 remove:
                                   - {PluginDir}
                           """;

        NarcoNetConfig config = await LoadAsync(Config($"  - {PluginDir}", profiles: profiles));

        ResolvedProfile resolved = ProfileResolver.Resolve(
            "headless", config.SyncPaths, config.Exclusions, config.Profiles);

        Assert.DoesNotContain(resolved.Exclusions, pattern => Glob.CreateNoEnd(pattern).IsMatch(ProbeFile));
    }

    [Fact]
    public async Task An_Unrelated_Profile_Removal_Still_Works()
    {
        // Only removals that would un-protect the plugin are dropped.
        string profiles = """
                          profiles:
                            headless:
                              exclusions:
                                remove:
                                  - BepInEx/plugins/OptOut/
                          """;

        NarcoNetConfig config = await LoadAsync(
            Config($"  - {PluginDir}\n  - BepInEx/plugins/OptOut/", profiles: profiles));

        ResolvedProfile resolved = ProfileResolver.Resolve(
            "headless", config.SyncPaths, config.Exclusions, config.Profiles);

        Assert.DoesNotContain("BepInEx/plugins/OptOut/", resolved.Exclusions);
        Assert.Empty(resolved.UnmatchedRemovals);
    }

    [Fact]
    public async Task The_Shipped_Template_Already_Protects_Itself()
    {
        NarcoNetConfig config = await LoadAsync(ConfigService.DefaultYamlConfig);

        Assert.True(Protects(config));
        Assert.False(Announced, "the template ships the exclusion, so nothing should need adding");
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
