using NarcoNet.Server.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Reading what a plugin says about itself out of its own metadata, without loading it.
///
///     The happy path runs against a real BepInEx build rather than something synthesised, because
///     what this parses is whatever the mod author's compiler emitted, and a fixture written to match
///     the reader would only prove the reader agrees with itself.
/// </summary>
public class PluginMetadataTests
{
    /// <summary>A real, published BepInEx plugin. Committed so this runs on every machine.</summary>
    private static string SamplePlugin => Fixture("sample-plugin.dll");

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

    [Fact]
    public void A_Plugin_Reports_The_Name_And_Version_A_Player_Would_Recognise()
    {
        PluginIdentity? identity = PluginMetadata.Read(SamplePlugin);

        Assert.NotNull(identity);
        Assert.Equal("flir.enemymarkers", identity.Guid);
        Assert.Equal("1.4.0", identity.Version);

        // The display name, not the file name. This is the point of reading the attribute at all.
        Assert.Equal("Enemy Markers", identity.Name);
    }

    [Fact]
    public void The_Reported_Name_Need_Not_Match_The_File()
    {
        // 'Enemy Markers' lives in flir.enemymarkers.dll, which is why a mod list built from file
        // names says something different from one built from what the game reads.
        PluginIdentity? identity = PluginMetadata.Read(SamplePlugin);

        Assert.NotEqual(Path.GetFileNameWithoutExtension(SamplePlugin), identity!.Name);
    }

    [Fact]
    public void Reading_Does_Not_Hold_The_File_Open()
    {
        // A server that locked every plugin it inspected would stop uploads replacing them.
        PluginMetadata.Read(SamplePlugin);

        using FileStream exclusive = new(SamplePlugin, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.True(exclusive.CanRead);
    }

    [Fact]
    public void A_File_Another_Process_Holds_Open_Is_Still_Readable()
    {
        // Which on Windows is every plugin, while the game is running.
        using FileStream held = new(SamplePlugin, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        Assert.NotNull(PluginMetadata.Read(SamplePlugin));
    }

    [Fact]
    public void A_Managed_Assembly_That_Is_Not_A_Plugin_Has_No_Identity()
    {
        // The test assembly itself: real metadata, no BepInPlugin.
        string self = typeof(PluginMetadataTests).Assembly.Location;

        Assert.Null(PluginMetadata.Read(self));
    }

    [Fact]
    public void Something_That_Is_Not_An_Assembly_Is_Not_An_Error()
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".dll");
        File.WriteAllBytes(path, [0x4D, 0x5A, 0x01, 0x02, 0x03, 0x04]);

        try
        {
            Assert.Null(PluginMetadata.Read(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(64)]
    [InlineData(512)]
    [InlineData(4096)]
    public void A_Truncated_Plugin_Is_Not_An_Error(int keep)
    {
        // An upload interrupted, or a disk that filled. Nothing here may throw at a caller walking a
        // directory of them.
        byte[] whole = File.ReadAllBytes(SamplePlugin);
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".dll");
        File.WriteAllBytes(path, whole[..Math.Min(keep, whole.Length)]);

        try
        {
            PluginMetadata.Read(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_Missing_File_Is_Not_An_Error()
    {
        Assert.Null(PluginMetadata.Read(Path.Combine(Path.GetTempPath(), "no-such-plugin.dll")));
    }

    [Fact]
    public void A_Directory_Is_Not_An_Error()
    {
        Assert.Null(PluginMetadata.Read(Path.GetTempPath()));
    }

    [Fact]
    public void The_Fixture_Declares_The_Spt_It_Needs()
    {
        PluginDependency dependency = Assert.Single(PluginMetadata.ReadDependencies(SamplePlugin));

        Assert.Equal("com.SPT.core", dependency.Guid);
        Assert.Equal("4.0.0", dependency.Minimum);
        Assert.True(dependency.Hard);
    }

    /// <summary>
    ///     The two overloads, read off blobs this repository's own compiler emitted.
    ///
    ///     <see cref="BepInDependency"/> here is a stand-in: BepInEx is not referenced, and the
    ///     reader matches on the type name alone, so what the compiler writes for these is the same
    ///     blob a real plugin carries.
    /// </summary>
    private static PluginDependency Declared(string guid)
    {
        IReadOnlyList<PluginDependency> found =
            PluginMetadata.ReadDependencies(typeof(PluginMetadataTests).Assembly.Location);

        return Assert.Single(found, dependency => dependency.Guid == guid);
    }

    [Fact]
    public void A_Stated_Version_Is_A_Hard_Dependency()
    {
        PluginDependency dependency = Declared("test.version.overload");

        Assert.Equal("2.1.0", dependency.Minimum);
        Assert.True(dependency.Hard);
    }

    [Fact]
    public void A_Bare_Dependency_Is_Hard()
    {
        // No flags written, so the compiler fills in the attribute's own default.
        PluginDependency dependency = Declared("test.bare");

        Assert.Null(dependency.Minimum);
        Assert.True(dependency.Hard);
    }

    [Fact]
    public void A_Soft_Dependency_Is_Not_Hard()
    {
        // BepInEx loads the plugin without this one present; it only orders the two.
        PluginDependency dependency = Declared("test.soft");

        Assert.Null(dependency.Minimum);
        Assert.False(dependency.Hard);
    }

    [Fact]
    public void An_Explicit_Hard_Flag_Is_Hard()
    {
        Assert.True(Declared("test.hard").Hard);
    }

    [Fact]
    public void Flags_Are_Not_Read_As_A_Version()
    {
        // The enum's bytes put a NUL where a version's first digit would be, which is the only thing
        // telling the two overloads apart.
        Assert.All(
            new[] { "test.bare", "test.soft", "test.hard" },
            guid => Assert.Null(Declared(guid).Minimum));
    }
}

/// <summary>What BepInEx means by a dependency it will and will not start without.</summary>
[Flags]
internal enum DependencyFlags
{
    HardDependency = 1,
    SoftDependency = 2,
}

/// <summary>
///     Stands in for BepInEx's attribute, which is not referenced here. Named exactly as BepInEx
///     names it, which is what the reader matches on.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
internal sealed class BepInDependency : Attribute
{
    public BepInDependency(string dependencyGuid, DependencyFlags flags = DependencyFlags.HardDependency)
    {
        DependencyGuid = dependencyGuid;
        Flags = flags;
    }

    public BepInDependency(string dependencyGuid, string minimumVersion)
    {
        DependencyGuid = dependencyGuid;
        MinimumVersion = minimumVersion;
    }

    public string DependencyGuid { get; }

    public DependencyFlags Flags { get; }

    public string? MinimumVersion { get; }
}

/// <summary>Carries the declarations the tests above read back out of this assembly.</summary>
[BepInDependency("test.version.overload", "2.1.0")]
[BepInDependency("test.bare")]
[BepInDependency("test.soft", DependencyFlags.SoftDependency)]
[BepInDependency("test.hard", DependencyFlags.HardDependency)]
internal sealed class DeclaresDependencies;
