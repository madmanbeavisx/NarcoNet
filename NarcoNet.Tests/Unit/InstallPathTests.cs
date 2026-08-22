using NarcoNet.Utilities;

namespace NarcoNet.Tests.Unit;

public class InstallPathTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "NarcoNetInstall");

    [Theory]
    [InlineData("BepInEx/plugins/AnyMod.dll")]
    [InlineData("BepInEx/plugins/deep/nested/AnyMod.dll")]
    [InlineData("NarcoNet_Data/PendingUpdates.json")]
    [InlineData("BepInEx/plugins/Mod (1)/thing.dll")]
    public void PathInsideTheInstall_Resolves(string relative)
    {
        Assert.True(InstallPath.TryResolve(Root, relative, out string full));
        Assert.StartsWith(Path.GetFullPath(Root), full, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PathWithHarmlessDotDot_ResolvesToWhereItActuallyLands()
    {
        // Containment is about where the path ends up, not about the characters in it.
        Assert.True(InstallPath.TryResolve(Root, "BepInEx/plugins/../config/thing.cfg", out string full));
        Assert.Equal(Path.GetFullPath(Path.Combine(Root, "BepInEx", "config", "thing.cfg")), full);
    }

    [Theory]
    [InlineData("../outside.dll")]
    [InlineData("../../../etc/passwd")]
    [InlineData("BepInEx/plugins/../../../outside.dll")]
    public void PathClimbingOutOfTheInstall_IsRefused(string relative)
    {
        Assert.False(InstallPath.TryResolve(Root, relative, out string full));
        Assert.Equal(string.Empty, full);
    }

    /// <summary>
    ///     Path.Combine returns a rooted second argument verbatim, dropping the base — so an absolute
    ///     path has to be refused before it gets there, not measured for containment afterwards.
    /// </summary>
    [Theory]
    [InlineData("/etc/passwd")]
    [InlineData(@"C:\Windows\System32\evil.dll")]
    [InlineData(@"\\server\share\evil.dll")]
    public void AbsolutePath_IsRefused(string relative)
    {
        Assert.False(InstallPath.TryResolve(Root, relative, out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyPath_IsRefused(string relative)
    {
        Assert.False(InstallPath.TryResolve(Root, relative, out _));
    }

    [Fact]
    public void TheInstallRootItself_IsRefused()
    {
        // Nothing NarcoNet syncs is the game folder, and 'delete the game folder' is the one
        // outcome worth ruling out structurally.
        Assert.False(InstallPath.TryResolve(Root, ".", out _));
        Assert.False(InstallPath.TryResolve(Root, "BepInEx/..", out _));
    }

    [Fact]
    public void SiblingSharingThePrefix_IsRefused()
    {
        // The trailing separator is the whole point: without it 'NarcoNetInstall' contains
        // 'NarcoNetInstallBackup'.
        Assert.False(InstallPath.TryResolve(Root, "../NarcoNetInstallBackup/thing.dll", out _));
    }
}
