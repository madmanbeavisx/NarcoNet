using NarcoNet.Utilities.Settings;

namespace NarcoNet.Tests.Settings;

public sealed class ReceivedValuesTests : IDisposable
{
    private const string Server = "aaaaaaaa-1111-1111-1111-111111111111";
    private const string Other = "bbbbbbbb-2222-2222-2222-222222222222";

    private readonly string _temp = Directory.CreateTempSubdirectory("narconet-received").FullName;
    private readonly List<string> _log = [];

    private string FilePath => Path.Combine(_temp, "NarcoNet_Data", ReceivedValues.FileName);

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private static SettingRule Start(int round, string key = "K", string file = "a.cfg") =>
        new(file, "S", key, "1", SettingRuleKind.Start, round, MenuChoice.Shown);

    private ReceivedValues Load() => ReceivedValues.Load(FilePath, _log.Add)!;

    private void Give(string server, params SettingRule[] rules)
    {
        ReceivedValues received = Load();
        received.Note(server, rules);
        Assert.True(received.Save(FilePath, _log.Add));
    }

    [Fact]
    public void A_Value_Is_Given_Once()
    {
        Assert.Equal(0, Load().RoundOf(Server, Start(1)));
        Give(Server, Start(1));
        Assert.Equal(1, Load().RoundOf(Server, Start(1)));
        Assert.False(RuleApplier.IsDue(Start(1), rule => Load().RoundOf(Server, rule)));
    }

    [Fact]
    public void A_Higher_Round_Gives_It_Again()
    {
        Give(Server, Start(1));
        Assert.True(RuleApplier.IsDue(Start(2), rule => Load().RoundOf(Server, rule)));
        Give(Server, Start(2));
        Assert.Equal(2, Load().RoundOf(Server, Start(2)));
    }

    [Fact]
    public void A_Lower_Round_Does_Not_Take_The_Note_Back()
    {
        Give(Server, Start(5));
        Give(Server, Start(2));
        Assert.Equal(5, Load().RoundOf(Server, Start(5)));
    }

    [Fact]
    public void Two_Servers_Do_Not_Share_Notes()
    {
        Give(Server, Start(3));
        Assert.Equal(0, Load().RoundOf(Other, Start(3)));
        Give(Other, Start(1));
        Assert.Equal((3, 1), (Load().RoundOf(Server, Start(1)), Load().RoundOf(Other, Start(1))));
    }

    [Fact]
    public void Only_The_Names_Count()
    {
        Give(Server, Start(3, file: "Maps.cfg"));
        Assert.Equal(3, Load().RoundOf(Server.ToUpperInvariant(), Start(1, file: "maps.CFG") with { Value = "other" }));
        Assert.Equal(0, Load().RoundOf(Server, Start(1, key: "k", file: "maps.cfg")));
    }

    [Fact]
    public void Locked_Values_Are_Not_Noted()
    {
        Give(Server, Start(1) with { Rule = SettingRuleKind.Locked });
        Assert.Equal(0, Load().RoundOf(Server, Start(1)));
    }

    [Fact]
    public void A_File_In_Use_Gives_Null()
    {
        Give(Server, Start(1));
        using (new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Null(ReceivedValues.Load(FilePath, _log.Add));
        }

        Assert.Single(_log);
    }

    [Fact]
    public void A_Read_Only_File_Gives_Null()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // Root may write it anyway, and the game only runs on Windows.
        }

        Give(Server, Start(1));
        var file = new FileInfo(FilePath) { IsReadOnly = true };
        try
        {
            Assert.Null(ReceivedValues.Load(FilePath, _log.Add));
        }
        finally
        {
            file.IsReadOnly = false;
        }
    }

    [Theory]
    [InlineData("[{]")]
    [InlineData("null")]
    [InlineData("{\"format\":1,\"servers\":{\"x\":[null]}}")]
    public void A_Damaged_List_Starts_Empty(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, text);
        Assert.Equal(0, Load().RoundOf(Server, Start(1)));
        Give(Server, Start(1));
        Assert.Equal(1, Load().RoundOf(Server, Start(1)));
    }

    [Fact]
    public void Remembers_What_Was_Taken_Over()
    {
        const string manager = "0123456789abcdef0123456789abcdef";
        ReceivedValues received = Load();
        Assert.False(received.HasTakenOver(manager));
        received.NoteTakenOver(manager);
        received.Save(FilePath, _log.Add);
        Assert.True(Load().HasTakenOver(manager));
    }
}
