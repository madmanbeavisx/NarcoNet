using NarcoNet.Server.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     The server directory is called 'SPT_Runtime' on Windows and 'spt' under the official Docker
///     image. Config files and the wire protocol always say 'SPT_Runtime'; only the filesystem sees
///     the real name. These pin the rewrite that makes that true, and the ways it must not fire.
/// </summary>
public class ServerDirAliasTests
{
    private const string Root = "/opt";
    private static ServerDirAlias Docker => new(Root, "spt");
    private static ServerDirAlias Windows => ServerDirAlias.Identity(Root);

    [Fact]
    public void A_Stock_Install_Is_Not_Aliased()
    {
        Assert.False(Windows.IsAliased);
        Assert.False(new ServerDirAlias(Root, "SPT_Runtime").IsAliased);
        // The name is how it is spelled on disk, so a case difference is still the same directory.
        Assert.False(new ServerDirAlias(Root, "spt_runtime").IsAliased);
    }

    [Fact]
    public void An_Unaliased_Install_Maps_Everything_To_Itself()
    {
        Assert.Equal("SPT_Runtime/user/mods", Windows.ToDisk("SPT_Runtime/user/mods"));
        Assert.Equal("SPT_Runtime/user/mods", Windows.ToCanonical("SPT_Runtime/user/mods"));
        Assert.Equal("BepInEx/plugins", Windows.ToDisk("BepInEx/plugins"));
    }

    [Theory]
    [InlineData("SPT_Runtime/user/mods", "spt/user/mods")]
    [InlineData("SPT_Runtime/user/mods/Realism/db/x.json", "spt/user/mods/Realism/db/x.json")]
    [InlineData("SPT_Runtime", "spt")]
    public void The_Server_Directory_Is_Rewritten_To_Its_Disk_Name(string canonical, string disk)
    {
        Assert.Equal(disk, Docker.ToDisk(canonical));
        Assert.Equal(canonical, Docker.ToCanonical(disk));
    }

    [Theory]
    [InlineData("BepInEx/plugins")]
    [InlineData("EscapeFromTarkov_Data/Managed/Unity.VectorGraphics.dll")]
    // A prefix is not a segment: a sibling directory whose name merely starts with the canonical
    // one must be left alone, or an admin's backup folder silently becomes the server directory.
    [InlineData("SPT_RuntimeBackup/user/mods")]
    [InlineData("SPT_Runtime2/user")]
    public void Everything_Else_Is_Untouched(string path)
    {
        Assert.Equal(path, Docker.ToDisk(path));
        Assert.Equal(path, Docker.ToCanonical(path));
    }

    [Theory]
    [InlineData("spt_runtime/user/mods")]
    [InlineData("SPT_RUNTIME/user/mods")]
    public void The_Segment_Match_Is_Case_Insensitive(string canonical)
    {
        // Windows admins transcribe the folder name by eye, so the case they write is not reliable.
        Assert.StartsWith("spt/", Docker.ToDisk(canonical), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SPT_Runtime/user/mods/Some Mod/a b.dll")]
    [InlineData("SPT_Runtime/user/mods")]
    [InlineData("BepInEx/plugins/x.dll")]
    public void Canonical_Survives_A_Round_Trip(string canonical)
    {
        Assert.Equal(canonical, Docker.ToCanonical(Docker.ToDisk(canonical)));
    }

    [Fact]
    public void Backslashes_Are_Normalised()
    {
        // Config files are hand-written and Windows admins use backslashes.
        Assert.Equal("spt/user/mods", Docker.ToDisk(@"SPT_Runtime\user\mods"));
        Assert.Equal("BepInEx/plugins", Docker.ToDisk(@"BepInEx\plugins"));
    }

    [Fact]
    public void Full_Paths_Resolve_Through_The_Alias()
    {
        Assert.Equal(
            Path.GetFullPath("/opt/spt/user/mods"),
            Docker.ResolveFullPath("SPT_Runtime/user/mods"));

        Assert.Equal(
            Path.GetFullPath("/opt/BepInEx/plugins"),
            Docker.ResolveFullPath("BepInEx/plugins"));
    }

    [Fact]
    public void The_Disk_Spelling_Is_Recognised_So_It_Can_Be_Refused()
    {
        // ToDisk does not rewrite it — 'spt' is not the canonical name — so it would resolve inside
        // the sync path root and address the same file under a second name.
        Assert.True(Docker.IsDiskSpelling("spt/user/mods/x.dll"));
        Assert.True(Docker.IsDiskSpelling("SPT/user/mods/x.dll"));
        Assert.False(Docker.IsDiskSpelling("SPT_Runtime/user/mods/x.dll"));
        Assert.False(Docker.IsDiskSpelling("BepInEx/plugins/x.dll"));
    }

    [Fact]
    public void An_Unaliased_Install_Has_No_Second_Spelling_To_Refuse()
    {
        // A Windows game root may legitimately contain a folder called 'spt'; with no alias in play
        // it is an ordinary directory and must stay addressable.
        Assert.False(Windows.IsDiskSpelling("spt/user/mods/x.dll"));
    }

    [Theory]
    [InlineData("SPT_Runtime/user", "SPT_Runtime")]
    [InlineData("SPT_Runtime", "SPT_Runtime")]
    [InlineData(@"BepInEx\plugins\x.dll", "BepInEx")]
    [InlineData("", "")]
    public void First_Segment_Is_Extracted_For_Either_Separator(string path, string expected)
    {
        Assert.Equal(expected, ServerDirAlias.FirstSegment(path));
    }

    [Fact]
    public void An_Empty_Server_Directory_Name_Falls_Back_To_Canonical()
    {
        // An operator setting NARCONET_SERVER_DIR= (empty) must not produce a mapping to nothing.
        Assert.False(new ServerDirAlias(Root, "").IsAliased);
        Assert.False(new ServerDirAlias(Root, "   ").IsAliased);
    }
}
