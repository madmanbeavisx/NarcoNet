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
}
