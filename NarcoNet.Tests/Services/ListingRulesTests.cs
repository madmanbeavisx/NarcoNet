using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

using Files = Dictionary<string, Dictionary<string, ModFile>>;

/// <summary>
///     First-time files and group files on the client. Every test runs the rules and then the
///     ordinary comparison, because what counts is what a player's files go through.
/// </summary>
public class ListingRulesTests : IDisposable
{
    private const string Server = "11111111-1111-1111-1111-111111111111";
    private const string OtherServer = "22222222-2222-2222-2222-222222222222";
    private const string Plugins = "BepInEx/plugins";
    private const string Preset = Plugins + "/SAIN/hard.json";
    private const string Tool = Plugins + "/AdminTool/Tool.dll";
    private const string Common = Plugins + "/Common.dll";

    private readonly string _root = Directory.CreateTempSubdirectory("narconet-rules").FullName;

    /// <summary>What the player has: file to contents. The hash is simply the contents.</summary>
    private readonly Dictionary<string, string> _disk = new(StringComparer.OrdinalIgnoreCase) { [Common] = "c" };

    private Delivered _record = new();
    private bool _readable = true;

    public void Dispose()
    {
        Directory.Delete(_root, true);
        GC.SuppressFinalize(this);
    }

    private sealed record Outcome(List<string> Added, List<string> Updated, List<string> Removed, List<string> GroupRemovals);

    private static ModFile Always(string hash) => new(hash);
    private static ModFile Once(string hash, int round = 1) => new(hash, Once: round);
    private static ModFile Group(string hash) => new(hash, Group: true);

    /// <summary>One sync. The player accepts everything unless told otherwise.</summary>
    private Outcome Run(
        Dictionary<string, ModFile> listed, bool known = true, string server = Server, bool accept = true, bool ask = true)
    {
        Files local = new() { [Plugins] = _disk.ToDictionary(f => f.Key, f => new ModFile(f.Value), StringComparer.OrdinalIgnoreCase) };
        Files remote = ask
            ? new() { [Plugins] = new Dictionary<string, ModFile>(listed) { [Common] = Always("c") } }
            : [];

        ListingRules.Exclusions([], _record, server, known);
        List<string> groupRemovals = ListingRules.Apply(
            local, remote, _record, server, known, _readable, _disk.ContainsKey, ask ? [] : [Plugins]);
        _readable = true;

        if (!ask)
        {
            return new Outcome([], [], [.. local[Plugins].Keys], groupRemovals);
        }

        Sync.CompareModFiles(_root, [new SyncPath(Plugins)], local, remote,
            out Dictionary<string, List<string>> added, out Dictionary<string, List<string>> updated,
            out Dictionary<string, List<string>> removed, out _);

        var fetched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (accept)
        {
            foreach (string file in added[Plugins].Concat(updated[Plugins]))
            {
                _disk[file] = listed[file].Hash;
                fetched.Add(file);
            }
        }

        foreach (string file in removed[Plugins].Concat(groupRemovals))
        {
            _disk.Remove(file);
        }

        ListingRules.Note(remote, fetched, _record, server, known, _disk.ContainsKey);

        return new Outcome(added[Plugins], updated[Plugins], removed[Plugins], groupRemovals);
    }

    private static void AssertNothing(Outcome outcome)
    {
        Assert.Empty(outcome.Added);
        Assert.Empty(outcome.Updated);
        Assert.Empty(outcome.Removed);
        Assert.Empty(outcome.GroupRemovals);
    }

    [Fact]
    public void A_New_Player_Gets_It() => Assert.Equal([Preset], Run(new() { [Preset] = Once("1") }).Added);

    [Fact]
    public void A_Player_Who_Has_It_Keeps_Theirs()
    {
        _disk[Preset] = "mine";

        AssertNothing(Run(new() { [Preset] = Once("1") }));
        Assert.Equal(1, _record.RoundOf(Server, Preset));
    }

    [Fact]
    public void A_Changed_File_Is_Not_An_Update()
    {
        Run(new() { [Preset] = Once("1") });
        _disk[Preset] = "mine";

        AssertNothing(Run(new() { [Preset] = Once("2") }));
        Assert.Equal("mine", _disk[Preset]);
    }

    [Fact]
    public void A_Deleted_File_Does_Not_Come_Back()
    {
        Run(new() { [Preset] = Once("1") });
        _disk.Remove(Preset);

        AssertNothing(Run(new() { [Preset] = Once("1") }));
        AssertNothing(Run(new() { [Preset] = Once("1") }));
    }

    [Fact]
    public void A_Higher_Round_Replaces_It_Once()
    {
        Run(new() { [Preset] = Once("1") });
        _disk[Preset] = "mine";

        Assert.Equal([Preset], Run(new() { [Preset] = Once("2", round: 2) }).Updated);

        _disk[Preset] = "mine again";
        AssertNothing(Run(new() { [Preset] = Once("2", round: 2) }));
    }

    [Fact]
    public void A_Higher_Round_Brings_Back_A_Deleted_File()
    {
        Run(new() { [Preset] = Once("1") });
        _disk.Remove(Preset);

        Assert.Equal([Preset], Run(new() { [Preset] = Once("2", round: 2) }).Added);
    }

    [Fact]
    public void A_Declined_File_Is_Offered_Again()
    {
        Run(new() { [Preset] = Once("1") }, accept: false);
        Assert.Equal([Preset], Run(new() { [Preset] = Once("1") }).Added);

        _disk[Preset] = "mine";
        Run(new() { [Preset] = Once("2", round: 2) }, accept: false);
        Assert.Equal([Preset], Run(new() { [Preset] = Once("2", round: 2) }).Updated);
    }

    [Fact]
    public void A_File_That_Already_Matches_A_New_Round_Has_Had_It()
    {
        _disk[Preset] = "2";
        AssertNothing(Run(new() { [Preset] = Once("2", round: 2) }));

        _disk[Preset] = "mine";
        AssertNothing(Run(new() { [Preset] = Once("2", round: 2) }));
    }

    [Fact]
    public void A_File_The_Server_Drops_Stays()
    {
        Run(new() { [Preset] = Once("1") });

        AssertNothing(Run([]));
        Assert.Contains(Preset, _disk.Keys);
    }

    [Fact]
    public void A_File_That_Became_Always_Match_Is_Updated()
    {
        Run(new() { [Preset] = Once("1") });
        _disk[Preset] = "mine";

        Assert.Equal([Preset], Run(new() { [Preset] = Always("2") }).Updated);
    }

    [Fact]
    public void What_Was_Given_Once_Stays_The_Players_While_The_Server_Does_Not_Know_Them()
    {
        // First-time only for admins, and an ordinary file for everybody else.
        Run(new() { [Preset] = Once("1") });
        _disk[Preset] = "mine";

        AssertNothing(Run(new() { [Preset] = Always("1") }, known: false));
        Assert.Equal("mine", _disk[Preset]);
    }

    [Fact]
    public void Someone_Who_Never_Signs_In_Still_Gets_Updates()
    {
        // The standalone client without --player.
        Run(new() { [Preset] = Once("1") }, known: false);

        Assert.Equal([Preset], Run(new() { [Preset] = Always("2") }, known: false).Updated);
    }

    [Fact]
    public void Exclusions_Of_A_Group_Hold_While_The_Server_Does_Not_Know_The_Player()
    {
        Assert.Equal(["a", "mine"], ListingRules.Exclusions(["a", "mine"], _record, Server, playerKnown: true));

        Assert.Equal(["a", "b", "mine"], ListingRules.Exclusions(["a", "b"], _record, Server, playerKnown: false).Order());
        Assert.Equal(["a"], ListingRules.Exclusions(["a"], _record, OtherServer, playerKnown: false));

        // Known again, and no longer in the group.
        Assert.Equal(["a"], ListingRules.Exclusions(["a"], _record, Server, playerKnown: true));
        Assert.Equal(["a"], ListingRules.Exclusions(["a"], _record, Server, playerKnown: false));
    }

    [Fact]
    public void Another_Server_Does_Not_Delete_What_Was_Given_Once()
    {
        // It would be lost for good: the first server has noted that the player had it.
        Run(new() { [Preset] = Once("1") });
        _disk[Preset] = "mine";

        AssertNothing(Run([], server: OtherServer));
        Assert.Equal("mine", _disk[Preset]);
    }

    [Fact]
    public void Two_Servers_Do_Not_Share_Notes()
    {
        Run(new() { [Preset] = Once("1") });
        _disk.Remove(Preset);

        Assert.Equal([Preset], Run(new() { [Preset] = Once("1") }, server: OtherServer).Added);
        Assert.Empty(Run([], server: OtherServer).GroupRemovals);
    }

    [Fact]
    public void Another_Server_Does_Not_Take_Group_Files_Away_As_Such()
    {
        Run(new() { [Tool] = Group("t") });

        Assert.Empty(Run([], server: OtherServer).GroupRemovals);
    }

    [Fact]
    public void Paths_Compare_Without_Regard_To_Case()
    {
        Run(new() { [Preset] = Once("1") });
        _disk[Preset] = "mine";

        AssertNothing(Run(new() { [Preset.ToUpperInvariant()] = Once("2") }));
    }

    [Fact]
    public void An_Admin_Gets_And_Keeps_The_Mod()
    {
        Assert.Equal([Tool], Run(new() { [Tool] = Group("t") }).Added);
        AssertNothing(Run(new() { [Tool] = Group("t") }));
        Assert.Equal([Tool], Run(new() { [Tool] = Group("t2") }).Updated);
    }

    [Fact]
    public void A_Former_Admin_Loses_The_Mod()
    {
        Run(new() { [Tool] = Group("t") });

        Outcome outcome = Run([]);

        Assert.Equal([Tool], outcome.GroupRemovals);
        Assert.Empty(outcome.Removed);
        AssertNothing(Run([]));
        Assert.Empty(_record.GroupFiles(Server));
    }

    [Fact]
    public void An_Admin_Keeps_It_When_The_Server_Does_Not_Know_Them()
    {
        Run(new() { [Tool] = Group("t") });

        AssertNothing(Run([], known: false));
        AssertNothing(Run([], known: false));
        Assert.Equal([Tool], Run([]).GroupRemovals);
    }

    [Fact]
    public void A_Removal_That_Did_Not_Happen_Is_Tried_Again()
    {
        Run(new() { [Tool] = Group("t") });
        Run([]);

        // Still there, because the game had it open.
        _record.SetGroupFiles(Server, [Tool]);
        _disk[Tool] = "t";
        ListingRules.Note(new() { [Plugins] = [] }, new HashSet<string>(), _record, Server, true, _disk.ContainsKey);

        Assert.Equal([Tool], Run([]).GroupRemovals);
    }

    [Fact]
    public void A_Group_File_That_Everyone_Gets_Now_Is_No_Longer_A_Group_File()
    {
        Run(new() { [Tool] = Group("t") });

        AssertNothing(Run(new() { [Tool] = Always("t") }));
        Assert.Empty(_record.GroupFiles(Server));
    }

    [Fact]
    public void A_First_Time_File_Of_A_Group_Stays_With_The_Player()
    {
        Run(new() { [Tool] = new ModFile("t", Group: true, Once: 1) });

        AssertNothing(Run([]));
    }

    [Fact]
    public void A_Path_The_Player_Switched_Off_Is_Not_A_Lost_Group()
    {
        Run(new() { [Tool] = Group("t") });

        Outcome outcome = Run([], ask: false);

        // Left to the uninstall of that path, which goes by its own record.
        Assert.Empty(outcome.GroupRemovals);
        Assert.Contains(Tool, outcome.Removed);
    }

    [Fact]
    public void A_Path_That_Is_Gone_With_The_Group_Takes_Its_Files_Along()
    {
        _record.SetGroupFiles(Server, ["Admin/tool.exe", "AdminNotes/mine.txt"]);

        List<string> lost = ListingRules.Apply([], [], _record, Server, true, true, _ => true, ["AdminNotes"]);

        Assert.Equal(["Admin/tool.exe"], lost);
    }

    [Fact]
    public void A_File_The_Server_Cannot_Read_Is_Left_Alone()
    {
        _disk[Preset] = "mine";

        AssertNothing(Run(new() { [Preset] = Once("", round: 5), [Tool] = Group("") }));
    }

    [Fact]
    public void A_Damaged_Record_Changes_Nothing()
    {
        _disk[Preset] = "mine";
        _readable = false;

        AssertNothing(Run(new() { [Preset] = Once("2", round: 2), [Tool] = new ModFile("t", Once: 1) }));

        // Nor afterwards, although the record is a new one by then.
        AssertNothing(Run(new() { [Preset] = Once("2", round: 2), [Tool] = new ModFile("t", Once: 1) }));
    }

    [Fact]
    public void The_Record_Survives_Being_Written_And_Read()
    {
        string file = Path.Combine(_root, "NarcoNet_Data", "Delivered.json");
        _record.SetRound(Server, Preset, 3);
        _record.SetGroupFiles(Server, [Tool]);
        _record.SetExclusions(Server, ["**/*.log"]);

        Delivered.Save(file, _record, Assert.Fail);
        Delivered read = Delivered.Load(file, Assert.Fail, out bool readable);

        Assert.True(readable);
        Assert.Equal(3, read.RoundOf(Server.ToUpperInvariant(), Preset.ToUpperInvariant()));
        Assert.Equal([Tool], read.GroupFiles(Server));
        Assert.Equal(["**/*.log"], read.ExclusionsOf(Server));
        Assert.Null(read.ExclusionsOf(OtherServer));
        Assert.Equal(0, read.RoundOf(OtherServer, Preset));
        Assert.Equal(["Delivered.json"], Directory.GetFiles(Path.GetDirectoryName(file)!).Select(Path.GetFileName));
    }

    [Fact]
    public void A_Missing_Record_Is_Empty_And_Readable()
    {
        Delivered.Load(Path.Combine(_root, "none.json"), Assert.Fail, out bool readable);

        Assert.True(readable);
    }

    [Theory]
    [InlineData("{ \"servers\": ")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{ \"servers\": null }")]
    [InlineData("{ \"servers\": { \"x\": null } }")]
    public void A_Damaged_Record_Is_Reported(string content)
    {
        string file = Path.Combine(_root, "damaged.json");
        File.WriteAllText(file, content);
        var reports = new List<string>();

        Delivered.Load(file, reports.Add, out bool readable);

        Assert.False(readable);
        Assert.Single(reports);
    }

    [Fact]
    public void A_File_Excluded_While_The_Player_Was_Starting_Is_Left_Alone()
    {
        // The server took it out of the listing between two answers, because it got its first rule.
        const string ruled = Plugins + "/Mod/Mod.cfg";
        Files local = new()
        {
            [Plugins] = new(StringComparer.OrdinalIgnoreCase)
                { [Common] = new("c"), [ruled.Replace('/', '\\')] = new("mine"), [Tool] = new("t") },
        };

        ListingRules.LeaveOut(local, [Glob.CreateNoEnd(ruled)]);

        Assert.Equal([Common, Tool], local[Plugins].Keys);
    }
}
