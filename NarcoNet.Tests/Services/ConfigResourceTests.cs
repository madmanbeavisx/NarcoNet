using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

using NarcoNet.Server.Services;

namespace NarcoNet.Tests.Services;

/// <summary>
///     The config template ships as files embedded in NarcoNet.Server.dll. One that goes missing
///     already fails the build, so what is left to guard is the seam below it: a LogicalName in the
///     csproj that no longer matches the name ConfigService asks for, which builds clean and hands
///     back nothing at runtime.
///
///     Content is covered by <see cref="ConfigServiceTests"/> — those read the same resources.
/// </summary>
public class ConfigResourceTests
{
    private static readonly Assembly Server = typeof(ConfigService).Assembly;

    public static TheoryData<string> TemplateResources =>
    [
        "NarcoNet.Server.Config.exclusions.yaml",
        "NarcoNet.Server.Config.header.yaml",
        "NarcoNet.Server.Config.profiles.yaml",
        "NarcoNet.Server.Config.sample-header.txt",
        "NarcoNet.Server.Config.settings.sample.yaml",
    ];

    private static byte[] RawBytes(string name)
    {
        Stream? stream = Server.GetManifestResourceStream(name);
        Assert.NotNull(stream);

        using (stream)
        {
            using MemoryStream buffer = new();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
    }

    /// <summary>
    ///     The whole point of this file. Asserting the exact set, not merely that ours are present,
    ///     also catches a stray file swept into the assembly.
    /// </summary>
    [Fact]
    public void TheServerAssemblyShipsExactlyTheResourcesWeExpect()
    {
        string[] expected =
        [
            "NarcoNet.Server.Config.exclusions.yaml",
            "NarcoNet.Server.Config.header.yaml",
            "NarcoNet.Server.Config.profiles.yaml",
            "NarcoNet.Server.Config.sample-header.txt",
            "NarcoNet.Server.Config.settings.sample.yaml",
            "NarcoNet.Server.Generated.narconet.openapi.json",
        ];

        Assert.Equal(expected, Server.GetManifestResourceNames().Order());
    }

    [Theory]
    [MemberData(nameof(TemplateResources))]
    public void EveryTemplateResourceHasContent(string name)
    {
        Assert.NotEmpty(RawBytes(name));
    }

    /// <summary>
    ///     .gitattributes pins these to LF. Without it 'text=auto' hands a Windows checkout CRLF and
    ///     bakes it into the assembly, so the shipped bytes would depend on the build host.
    /// </summary>
    [Theory]
    [MemberData(nameof(TemplateResources))]
    public void EveryTemplateResourceIsCommittedWithUnixLineEndings(string name)
    {
        Assert.DoesNotContain((byte)'\r', RawBytes(name));
    }

    /// <summary>
    ///     Glob matching is case-insensitive, so a misspelt BepInEx still excludes what it should and
    ///     surfaces instead as a baffling mismatch wherever something compares the strings ordinally.
    ///     Cheap to pin, and these are files people now edit by hand.
    /// </summary>
    [Theory]
    [MemberData(nameof(TemplateResources))]
    public void EveryTemplateResourceSpellsBepInExTheSameWay(string name)
    {
        string[] variants = Regex
            .Matches(Encoding.UTF8.GetString(RawBytes(name)), "bepinex", RegexOptions.IgnoreCase)
            .Select(match => match.Value)
            .Where(spelling => !spelling.Equals("BepInEx", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Assert.True(variants.Length == 0, $"{name} also spells it: {string.Join(", ", variants)}");
    }

    [Theory]
    [MemberData(nameof(TemplateResources))]
    public void NoTemplateResourceCarriesAByteOrderMark(string name)
    {
        byte[] bytes = RawBytes(name);

        Assert.False(
            bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
            $"{name} starts with a UTF-8 BOM");
    }

    [Fact]
    public void TheTemplateIsTheThreeSectionsInOrder()
    {
        string template = ConfigService.DefaultYamlConfig;

        int header = template.IndexOf(ConfigService.DefaultConfigHeader, StringComparison.Ordinal);
        int profiles = template.IndexOf(ConfigService.DefaultProfilesSection, StringComparison.Ordinal);
        int exclusions = template.IndexOf(ConfigService.DefaultConfigExclusions, StringComparison.Ordinal);

        Assert.Equal(0, header);
        Assert.True(profiles > header, "the profiles section must follow the header");
        Assert.True(exclusions > profiles, "the exclusions section must follow the profiles section");
    }

    /// <summary>
    ///     AddProfilesSectionIfAbsentAsync appends this same block to a config that predates
    ///     profiles, and decides whether to by looking for it. A template shipping it twice would
    ///     leave that path with nothing to detect.
    /// </summary>
    [Fact]
    public void TheProfilesSectionAppearsOnceInTheTemplate()
    {
        string template = ConfigService.DefaultYamlConfig;
        string section = ConfigService.DefaultProfilesSection;

        int count = 0;
        for (int i = template.IndexOf(section, StringComparison.Ordinal); i >= 0;
             i = template.IndexOf(section, i + 1, StringComparison.Ordinal))
        {
            count++;
        }

        Assert.Equal(1, count);
    }

    /// <summary>
    ///     Each file carries the trailing newline the literal it replaced did not, and ReadResource
    ///     takes exactly one back off. Strip none and every section gains a blank line; strip greedily
    ///     and a section that means to end on one loses it.
    /// </summary>
    [Theory]
    [InlineData("NarcoNet.Server.Config.header.yaml")]
    [InlineData("NarcoNet.Server.Config.profiles.yaml")]
    [InlineData("NarcoNet.Server.Config.exclusions.yaml")]
    public void EachSectionIsItsFileLessExactlyOneTrailingNewline(string name)
    {
        Dictionary<string, string> loaded = new(StringComparer.Ordinal)
        {
            ["NarcoNet.Server.Config.header.yaml"] = ConfigService.DefaultConfigHeader,
            ["NarcoNet.Server.Config.profiles.yaml"] = ConfigService.DefaultProfilesSection,
            ["NarcoNet.Server.Config.exclusions.yaml"] = ConfigService.DefaultConfigExclusions,
        };

        Assert.Equal(Encoding.UTF8.GetString(RawBytes(name)), loaded[name] + "\n");
    }
}
