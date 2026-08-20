using System.Text.RegularExpressions;

using NarcoNet.Server;
using NarcoNet.Utilities;

using Version = SemanticVersioning.Version;

namespace NarcoNet.Tests.Services;

/// <summary>
///     The mod declares which SPT versions it runs on. SPT checks that range at load and refuses the
///     mod when it does not match — with nothing wrong in the build, so it passes every other test
///     here and then fails on a real server.
///
///     These tie the declared range to the SPT package actually being built against, so bumping one
///     without the other is a test failure rather than a mod that silently stops loading.
/// </summary>
public class ModMetadataTests
{
    private static readonly ModMetadata Metadata = new();

    /// <summary>Version of the SPT server package NarcoNet.Server compiles against.</summary>
    private static string SptPackageVersion()
    {
        string csproj = Path.Combine(RepositoryRoot(), "NarcoNet.Server", "NarcoNet.Server.csproj");

        // Matched by suffix, not by the full package name: 4.1.3 renamed SPTarkov.* to SPTushonka.*
        // without changing anything else, and the next rename should not break this test either.
        Match match = Regex.Match(
            File.ReadAllText(csproj),
            "<PackageReference\\s+Include=\"[^\"]*Server\\.Core\"\\s+Version=\"([^\"]+)\"",
            RegexOptions.IgnoreCase);

        Assert.True(match.Success, $"No Server.Core PackageReference found in {csproj}");

        return match.Groups[1].Value;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);

        return directory!.FullName;
    }

    [Fact]
    public void The_Declared_Range_Accepts_The_Spt_Version_Being_Built_Against()
    {
        string packageVersion = SptPackageVersion();

        Assert.True(
            Metadata.SptVersion.IsSatisfied(packageVersion),
            $"ModMetadata.SptVersion ('{Metadata.SptVersion}') rejects {packageVersion}, the SPT version this "
            + "mod compiles against. SPT would refuse to load the mod.");
    }

    [Theory]
    // The 4.1 line, which is what '~4.1.0' is there to cover — patch releases must not need a bump.
    [InlineData("4.1.0")]
    [InlineData("4.1.2")]
    [InlineData("4.1.3")]
    [InlineData("4.1.99")]
    public void The_Whole_4_1_Line_Is_Accepted(string version)
    {
        Assert.True(Metadata.SptVersion.IsSatisfied(version), $"{version} should be accepted");
    }

    [Theory]
    // 4.0 is a different server: it names the server directory 'SPT', not 'SPT_Runtime'.
    [InlineData("4.0.13")]
    // A minor bump is where SPT breaks mods, so it must not be claimed sight unseen.
    [InlineData("4.2.0")]
    [InlineData("5.0.0")]
    public void Other_Lines_Are_Not_Claimed(string version)
    {
        Assert.False(Metadata.SptVersion.IsSatisfied(version), $"{version} should not be accepted");
    }

    [Fact]
    public void The_Version_It_Reports_Is_The_Build_Version()
    {
        // Generated from <VersionPrefix> at build time, so this pins that the wiring still works.
        Assert.Equal(Version.Parse(NarcoNetVersion.Version), Metadata.Version);
    }
}
