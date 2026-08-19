using NarcoNet.Server.Services;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Detection of the game root and the real server directory name.
///
///     '&lt;gameRoot&gt;/&lt;serverDir&gt;/user/mods/&lt;ModFolder&gt;' is SPT's mod-loader contract rather than a
///     deployment convention, so up 3 from the mod folder is the server directory in every layout
///     where this mod can be running at all. These pin both supported deployments against that, and
///     pin the fallbacks for everything else.
/// </summary>
public class ServerPathDetectionTests
{
    private static string P(params string[] parts) => Path.GetFullPath(Path.Combine(parts));

    [Fact]
    public void The_Docker_Image_Layout_Is_Detected()
    {
        // ghcr.io/sp-tushonka/server-csharp installs to /opt/spt, so the server dir is 'spt'.
        ServerPathService.Layout layout = ServerPathService.Detect(
            null, P("/opt", "spt", "user", "mods", "NarcoNet-Server"), "/opt/spt");

        Assert.Equal(P("/opt"), layout.Alias.GameRoot);
        Assert.Equal("spt", layout.Alias.ActualServerDir);
        Assert.True(layout.Alias.IsAliased);
        Assert.Equal(ServerPathService.DetectionSource.ModFolder, layout.Source);
    }

    [Fact]
    public void A_Stock_Windows_Layout_Is_Detected_And_Not_Aliased()
    {
        ServerPathService.Layout layout = ServerPathService.Detect(
            null, P("/games", "SPT", "SPT_Runtime", "user", "mods", "NarcoNet-Server"), "/games/SPT/SPT_Runtime");

        Assert.Equal(P("/games/SPT"), layout.Alias.GameRoot);
        Assert.Equal("SPT_Runtime", layout.Alias.ActualServerDir);
        Assert.False(layout.Alias.IsAliased);
    }

    [Fact]
    public void Detection_Survives_A_Working_Directory_Somewhere_Else()
    {
        // The reason to prefer the mod folder over CWD: a server launched from elsewhere still
        // reports the right layout.
        ServerPathService.Layout layout = ServerPathService.Detect(
            null, P("/opt", "spt", "user", "mods", "NarcoNet-Server"), "/");

        Assert.Equal(P("/opt"), layout.Alias.GameRoot);
        Assert.Equal("spt", layout.Alias.ActualServerDir);
    }

    [Theory]
    // Not under user/mods at all — an unexpected layout must fall back rather than guess.
    [InlineData("/opt/spt/plugins/NarcoNet-Server")]
    [InlineData("/opt/spt/user/plugins/NarcoNet-Server")]
    [InlineData("/NarcoNet-Server")]
    public void An_Unexpected_Mod_Location_Falls_Back_To_The_Working_Directory(string modFolder)
    {
        ServerPathService.Layout layout = ServerPathService.Detect(null, P(modFolder), "/opt/spt");

        Assert.Equal(ServerPathService.DetectionSource.WorkingDirectory, layout.Source);
        Assert.Equal(P("/opt"), layout.Alias.GameRoot);
        // The working directory is the server directory, so the name is still recovered.
        Assert.Equal("spt", layout.Alias.ActualServerDir);
    }

    [Fact]
    public void With_No_Mod_Folder_The_Working_Directory_Reproduces_The_Old_Behaviour()
    {
        ServerPathService.Layout layout = ServerPathService.Detect(null, null, "/games/SPT/SPT_Runtime");

        Assert.Equal(P("/games/SPT"), layout.Alias.GameRoot);
        Assert.False(layout.Alias.IsAliased);
        Assert.Null(layout.ModFolder);
    }

    [Fact]
    public void The_Environment_Variable_Overrides_Detection()
    {
        ServerPathService.Layout layout = ServerPathService.Detect(
            "server-runtime", P("/opt", "spt", "user", "mods", "NarcoNet-Server"), "/opt/spt");

        Assert.Equal("server-runtime", layout.Alias.ActualServerDir);
        // The game root still comes from detection; only the name is overridden.
        Assert.Equal(P("/opt"), layout.Alias.GameRoot);
    }

    [Fact]
    public void The_Environment_Variable_Also_Overrides_The_Fallback()
    {
        ServerPathService.Layout layout = ServerPathService.Detect("spt", null, "/opt/whatever");

        Assert.Equal("spt", layout.Alias.ActualServerDir);
        Assert.True(layout.Alias.IsAliased);
    }

    [Fact]
    public void The_Mod_Folder_Is_Reported_So_The_Config_Is_Found_Beside_It()
    {
        string modFolder = P("/opt", "spt", "user", "mods", "NarcoNet-Server");

        ServerPathService.Layout layout = ServerPathService.Detect(null, modFolder, "/opt/spt");

        Assert.Equal(modFolder, layout.ModFolder);
    }

    [Fact]
    public void Case_Differences_In_User_Mods_Still_Match()
    {
        // Only Windows is case-insensitive on disk, but the check is a string comparison and must
        // not be the thing that decides a layout is unrecognised.
        ServerPathService.Layout layout = ServerPathService.Detect(
            null, P("/opt", "spt", "User", "Mods", "NarcoNet-Server"), "/opt/spt");

        Assert.Equal(ServerPathService.DetectionSource.ModFolder, layout.Source);
        Assert.Equal("spt", layout.Alias.ActualServerDir);
    }
}
