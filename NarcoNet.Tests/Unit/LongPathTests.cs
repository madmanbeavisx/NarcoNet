using NarcoNet.Utilities;

namespace NarcoNet.Tests.Unit;

public class LongPathTests
{
    private static readonly string LongTail = string.Join(@"\", Enumerable.Repeat("SBG_Small_RLS_base-SOO_LOD0", 12));

    [Fact]
    public void Extend_LeavesShortPathAlone()
    {
        const string path = @"C:\SPT\BepInEx\plugins\AnyMod.dll";

        Assert.Equal(path, LongPath.Extend(path));
    }

    [Fact]
    public void Extend_PrefixesLongDrivePath()
    {
        string path = @"C:\SPT\" + LongTail;

        Assert.Equal(@"\\?\" + path, LongPath.Extend(path));
    }

    [Fact]
    public void Extend_ConvertsForwardSlashes()
    {
        string path = @"C:\SPT\" + LongTail;

        Assert.Equal(@"\\?\" + path, LongPath.Extend(path.Replace('\\', '/')));
    }

    [Fact]
    public void Extend_PrefixesLongUncPath()
    {
        string tail = @"server\share\" + LongTail;

        Assert.Equal(@"\\?\UNC\" + tail, LongPath.Extend(@"\\" + tail));
    }

    [Theory]
    [InlineData(@"\\?\")]
    [InlineData(@"\\.\")]
    public void Extend_LeavesDevicePathAlone(string prefix)
    {
        string path = prefix + @"C:\SPT\" + LongTail;

        Assert.Equal(path, LongPath.Extend(path));
    }

    [Fact]
    public void Extend_LeavesRelativePathAlone()
    {
        Assert.Equal(LongTail, LongPath.Extend(LongTail));
    }

    [Fact]
    public void ForOpen_LeavesPathAloneOutsideNetFramework()
    {
        string path = @"C:\SPT\" + LongTail;

        Assert.Equal(path, LongPath.ForOpen(path));
    }
}
