using NarcoNet.Server.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Reading what a server mod declares through <c>IModMetadata</c>, which is the version SPT
///     itself reports.
///
///     The fixture is built the way real mods are built and deliberately disagrees with itself: it
///     declares 2.3.1 and its assembly says 0.0.1, because a project file that never sets a version
///     gets the SDK's default. A reader that took the easy number would pass every other test here
///     and still be wrong on every mod in the wild.
/// </summary>
public class ModMetadataReaderTests
{
    private static string SampleServerMod => Fixture("sample-server-mod.dll");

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
    public void A_Mod_Reports_What_It_Declares_Rather_Than_What_It_Was_Built_As()
    {
        DeclaredMod? declared = ModMetadataReader.Read(SampleServerMod);

        Assert.NotNull(declared);
        Assert.Equal("2.3.1", declared.Version);

        // Not 0.0.1, which is what the assembly carries and what the SDK picked on its own.
        Assert.NotEqual("0.0.1", declared.Version);
    }

    [Fact]
    public void A_Mod_Reports_The_Name_And_Guid_It_Declares()
    {
        DeclaredMod? declared = ModMetadataReader.Read(SampleServerMod);

        Assert.NotNull(declared);
        Assert.Equal("Sample Server Mod", declared.Name);
        Assert.Equal("sample.server.mod", declared.Guid);
    }

    [Fact]
    public void The_Version_Is_The_One_Built_As_A_Semantic_Version()
    {
        // SptVersion is a Range built from a literal the same way, one line further down the same
        // constructor. Taking the wrong one would report the SPT version a mod targets as the mod's.
        DeclaredMod? declared = ModMetadataReader.Read(SampleServerMod);

        Assert.NotNull(declared);
        Assert.DoesNotContain('~', declared.Version!);
    }

    [Fact]
    public void An_Assembly_Declaring_No_Metadata_Says_Nothing()
    {
        // A library a mod ships beside itself, and a client plugin, are both this.
        Assert.Null(ModMetadataReader.Read(SamplePlugin));
        Assert.Null(ModMetadataReader.Read(typeof(ModMetadataReaderTests).Assembly.Location));
    }

    [Fact]
    public void Nothing_Readable_Is_Not_An_Error()
    {
        Assert.Null(ModMetadataReader.Read(Path.Combine(Path.GetTempPath(), "no-such-mod.dll")));
        Assert.Null(ModMetadataReader.Read(Path.GetTempPath()));
    }

    [Fact]
    public void Something_That_Is_Not_An_Assembly_Is_Not_An_Error()
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".dll");
        File.WriteAllBytes(path, [0x4D, 0x5A, 0x01, 0x02, 0x03, 0x04]);

        try
        {
            Assert.Null(ModMetadataReader.Read(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Reading_Does_Not_Hold_The_File_Open()
    {
        ModMetadataReader.Read(SampleServerMod);

        using FileStream exclusive = new(SampleServerMod, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.True(exclusive.CanRead);
    }

    [Theory]
    [InlineData(64)]
    [InlineData(512)]
    [InlineData(2048)]
    public void A_Truncated_Mod_Is_Not_An_Error(int keep)
    {
        byte[] whole = File.ReadAllBytes(SampleServerMod);
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".dll");
        File.WriteAllBytes(path, whole[..Math.Min(keep, whole.Length)]);

        try
        {
            ModMetadataReader.Read(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Corrupted_Metadata_Does_Not_Throw()
    {
        // Walking a constructor's bytes is the one place here that could run off into operand data
        // and keep going. A scattering of flipped bytes is enough to show it cannot.
        byte[] whole = File.ReadAllBytes(SampleServerMod);

        for (var at = 0; at < whole.Length; at += 61)
        {
            byte[] damaged = [.. whole];
            damaged[at] ^= 0xFF;

            string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".dll");
            File.WriteAllBytes(path, damaged);

            try
            {
                ModMetadataReader.Read(path);
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
