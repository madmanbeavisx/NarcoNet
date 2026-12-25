using NarcoNet.Server.Utilities;

using Version = SemanticVersioning.Version;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Whether an upload would run on this SPT.
///
///     Run against real published mods rather than synthesised assemblies, because what this reads is
///     whatever the author's compiler emitted and the two halves declare compatibility in different
///     ways — a server mod states a range it must be inside, a client plugin states a floor it must
///     be above. A fixture written to match the reader would only prove the reader agrees with
///     itself.
/// </summary>
public class SptCompatibilityTests
{
    /// <summary>Asks for com.SPT.core 4.0.0 and runs happily on 4.1.x. The false-positive case.</summary>
    private static byte[] Plugin => File.ReadAllBytes(Fixture("sample-plugin.dll"));

    /// <summary>Declares SptVersion "~4.1.0".</summary>
    private static byte[] ServerMod => File.ReadAllBytes(Fixture("sample-server-mod.dll"));

    private const string PluginPath = "BepInEx/plugins/Some/plugin.dll";

    private const string ServerModPath = "SPT_Runtime/user/mods/Some/mod.dll";

    private static string Fixture(string name)
    {
        string directory = AppContext.BaseDirectory;

        for (int up = 0; up < 8 && directory.Length > 0; up++)
        {
            string candidate = Path.Combine(directory, "testdata", name);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = Path.GetDirectoryName(directory) ?? string.Empty;
        }

        throw new FileNotFoundException($"testdata/{name} was not found above the test output.");
    }

    private static IReadOnlyList<Incompatible> Check(string spt, params (string Path, byte[] Bytes)[] files) =>
        SptCompatibility.Check(new Version(spt), files);

    [Fact]
    public void A_Plugin_Asking_For_An_Older_Spt_Than_This_One_Is_Fine()
    {
        // The case that must never be reported. Enemy Markers asks for com.SPT.core 4.0.0 and works
        // on 4.1.3: BepInEx reads the version as a floor, so anything at or above it satisfies it.
        // Calling that a mismatch would flag most of the mods anyone has.
        Assert.Empty(Check("4.1.3", (PluginPath, Plugin)));
    }

    [Fact]
    public void A_Plugin_Asking_For_A_Newer_Spt_Than_This_One_Will_Not_Load()
    {
        IReadOnlyList<Incompatible> found = Check("3.9.0", (PluginPath, Plugin));

        Incompatible entry = Assert.Single(found);
        Assert.Equal(PluginPath, entry.Path);
        Assert.Contains("com.SPT.core", entry.Reason, StringComparison.Ordinal);
        Assert.Contains("BepInEx will not load it", entry.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("5.0.0")]
    [InlineData("5.1.2")]
    public void A_Plugin_Built_For_Spt_4_Will_Not_Load_On_5(string spt)
    {
        // Its floor of 4.0.0 is met, which is exactly why this needs saying: SPT 5.0 renamed the
        // plugin it asks for, so the dependency is missing whatever the version.
        Incompatible entry = Assert.Single(Check(spt, (PluginPath, Plugin)));

        Assert.Contains("com.SPT.core", entry.Reason, StringComparison.Ordinal);
        Assert.Contains("built for an older SPT", entry.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Server_Mod_Inside_Its_Declared_Range_Is_Fine()
    {
        Assert.Empty(Check("4.1.3", (ServerModPath, ServerMod)));
    }

    [Fact]
    public void A_Server_Mod_Outside_Its_Declared_Range_Will_Not_Load()
    {
        // "~4.1.0" allows 4.1.x and nothing else, and SPT enforces exactly that.
        IReadOnlyList<Incompatible> found = Check("4.0.0", (ServerModPath, ServerMod));

        Incompatible entry = Assert.Single(found);
        Assert.Contains("~4.1.0", entry.Reason, StringComparison.Ordinal);
        Assert.Contains("SPT will not load it", entry.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_Half_Is_Judged_The_Way_The_Thing_That_Loads_It_Judges()
    {
        // The same two files at 4.0.0: the plugin's floor of 4.0.0 is met, the server mod's range of
        // ~4.1.0 is not. Judging both the same way would get one of them wrong.
        IReadOnlyList<Incompatible> found = Check("4.0.0", (PluginPath, Plugin), (ServerModPath, ServerMod));

        Incompatible entry = Assert.Single(found);
        Assert.Equal(ServerModPath, entry.Path);
    }

    [Fact]
    public void An_Unknown_Spt_Version_Reports_Nothing()
    {
        // Nothing to compare against. Calling everything suspect would be worse than saying nothing,
        // because an admin can act on neither.
        Assert.Empty(SptCompatibility.Check(null, [(ServerModPath, ServerMod)]));
    }

    [Fact]
    public void A_Dependency_On_Something_That_Is_Not_Spt_Is_Not_This_Check_S_Business()
    {
        // DynamicMaps depends on Fika and on HeliCrash. Whether those are installed is a different
        // question, and one this cannot answer from an archive.
        IReadOnlyList<PluginDependency> dependencies = PluginMetadata.ReadDependencies(Fixture("sample-plugin.dll"));

        Assert.All(
            dependencies.Where(dependency => !dependency.Guid.StartsWith("com.SPT.", StringComparison.OrdinalIgnoreCase)),
            dependency => Assert.DoesNotContain(
                Check("4.1.3", (PluginPath, Plugin)),
                found => found.Reason.Contains(dependency.Guid, StringComparison.Ordinal)));
    }

    [Fact]
    public void Something_That_Is_Not_An_Assembly_Reports_Nothing()
    {
        Assert.Empty(Check("4.1.3", (PluginPath, [0x4D, 0x5A, 0x01, 0x02])));
        Assert.Empty(Check("4.1.3", (ServerModPath, [])));
    }
}
