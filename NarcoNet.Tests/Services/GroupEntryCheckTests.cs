using NarcoNet.Server.Models;
using NarcoNet.Server.Services;

namespace NarcoNet.Tests.Services;

/// <summary>
///     An 'only' entry that names nothing leaves the mod it was meant for open to everyone, so the
///     admin has to hear of it.
/// </summary>
public class GroupEntryCheckTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-entries").FullName;

    public GroupEntryCheckTests()
    {
        foreach (string file in new[] { "BepInEx/plugins/AdminTool.dll", "BepInEx/plugins/Esp/Esp.dll", "BepInEx/config/SAIN.cfg" })
        {
            string full = Path.Combine(_root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, "content");
        }
    }

    public void Dispose()
    {
        Directory.Delete(_root, true);
        GC.SuppressFinalize(this);
    }

    private List<string> Check(string[] only, string[]? firstTime = null) => GroupEntryCheck.Problems(
        new NarcoNetConfig
        {
            SyncPaths = [],
            Exclusions = [],
            FirstTime = [.. (firstTime ?? []).Select(path => new FirstTimeRule(path))],
            Profiles = new Dictionary<string, ProfileOverride>(StringComparer.OrdinalIgnoreCase)
            {
                ["admin"] = new() { FikaAdmins = true, Only = [.. only] },
            },
        }, TestPaths.Stock(_root));

    [Theory]
    [InlineData("BepInEx/plugins/AdminTool.dll")]
    [InlineData("bepinex/plugins/admintool.DLL")]
    [InlineData("BepInEx/plugins/Esp")]
    [InlineData("BepInEx/plugins/Admin*")]
    [InlineData("**/Esp.dll")]
    [InlineData("BepInEx/plugins/*/Esp.dll")]
    public void An_Entry_That_Names_Something_Is_Fine(string entry) => Assert.Empty(Check([entry]));

    [Theory]
    [InlineData("BepInEx/plugins/Missing")]
    [InlineData("BepInEx/nowhere/Missing.dll")]
    [InlineData("BepInEx/plugins/Missing*")]
    public void One_That_Names_Nothing_Is_Reported(string entry)
    {
        string problem = Assert.Single(Check([entry]));

        Assert.Contains($": {entry}'", problem);
        Assert.Contains("'admin'", problem);
    }

    [Fact]
    public void A_Forgotten_Extension_Is_Suggested() =>
        Assert.Contains("'BepInEx/plugins/AdminTool.dll'", Assert.Single(Check(["BepInEx/plugins/AdminTool"])));

    [Fact]
    public void First_Time_Entries_Are_Checked_As_Well() =>
        Assert.Contains(": BepInEx/config/SIAN.cfg'", Assert.Single(Check([], ["BepInEx/config/SAIN.cfg", "BepInEx/config/SIAN.cfg"])));
}
