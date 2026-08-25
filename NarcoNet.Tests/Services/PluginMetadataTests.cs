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

    /// <summary>
    ///     An assembly built the way a server mod is: versioned from its project file, with no plugin
    ///     attribute anywhere in it.
    /// </summary>
    private static string SampleServerMod => Fixture("sample-server-mod.dll");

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
    public void An_Assembly_Reports_The_Version_Its_Author_Set()
    {
        AssemblyIdentity? identity = PluginMetadata.ReadAssembly(SampleServerMod);

        Assert.NotNull(identity);
        Assert.Equal("Sample Server Mod", identity.Name);
        Assert.Equal("2.3.1", identity.Version);
    }

    [Fact]
    public void The_Commit_An_Assembly_Was_Built_From_Is_Not_Part_Of_Its_Version()
    {
        // The fixture's informational version is "2.3.1+9f2c1ab7deadbeef", as every SDK build that
        // has SourceLink on emits. Two builds of one release differ only after the plus.
        Assert.DoesNotContain('+', PluginMetadata.ReadAssembly(SampleServerMod)!.Version);
    }

    [Fact]
    public void An_Assembly_Version_Left_At_Its_Default_Does_Not_Win()
    {
        // The fixture's AssemblyVersion is 1.0.0.0 — untouched, as it is in most projects, because
        // changing it breaks binding. Reporting it would put every mod at 1.0.0.
        Assert.NotEqual("1.0.0.0", PluginMetadata.ReadAssembly(SampleServerMod)!.Version);
    }

    [Fact]
    public void A_Server_Mod_Is_The_Assembly_Declaring_Its_Metadata()
    {
        Assert.True(PluginMetadata.DeclaresModMetadata(SampleServerMod));
    }

    [Fact]
    public void A_Library_A_Server_Mod_Ships_Beside_Itself_Is_Not_One()
    {
        // The test assembly stands in for the YamlDotNets of the world: real metadata, no claim to
        // being a mod. Answering otherwise would let a dependency's version be reported as the mod's.
        Assert.False(PluginMetadata.DeclaresModMetadata(typeof(PluginMetadataTests).Assembly.Location));
        Assert.False(PluginMetadata.DeclaresModMetadata(SamplePlugin));
    }

    [Fact]
    public void Nothing_Unreadable_Declares_Mod_Metadata()
    {
        Assert.False(PluginMetadata.DeclaresModMetadata(Path.Combine(Path.GetTempPath(), "no-such-mod.dll")));
        Assert.False(PluginMetadata.DeclaresModMetadata(Path.GetTempPath()));
    }

    [Fact]
    public void An_Assembly_Reading_Does_Not_Hold_The_File_Open()
    {
        PluginMetadata.ReadAssembly(SampleServerMod);

        using FileStream exclusive = new(SampleServerMod, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.True(exclusive.CanRead);
    }

    [Fact]
    public void A_Plugin_Also_Answers_As_An_Assembly()
    {
        // Nothing stops a mixed mod shipping the same assembly both sides, and the two readers must
        // not disagree about which file they can read.
        AssemblyIdentity? identity = PluginMetadata.ReadAssembly(SamplePlugin);

        Assert.NotNull(identity);
        Assert.Equal("1.4.0", identity.Version);
    }

    [Fact]
    public void Something_That_Is_Not_An_Assembly_Has_No_Identity()
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".dll");
        File.WriteAllBytes(path, [0x4D, 0x5A, 0x01, 0x02, 0x03, 0x04]);

        try
        {
            Assert.Null(PluginMetadata.ReadAssembly(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_Missing_File_Has_No_Assembly_Identity()
    {
        Assert.Null(PluginMetadata.ReadAssembly(Path.Combine(Path.GetTempPath(), "no-such-mod.dll")));
    }

    [Theory]
    [InlineData(64)]
    [InlineData(512)]
    [InlineData(2048)]
    public void A_Truncated_Assembly_Is_Not_An_Error(int keep)
    {
        byte[] whole = File.ReadAllBytes(SampleServerMod);
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".dll");
        File.WriteAllBytes(path, whole[..Math.Min(keep, whole.Length)]);

        try
        {
            PluginMetadata.ReadAssembly(path);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
