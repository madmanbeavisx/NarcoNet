using Microsoft.Extensions.Logging;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Which group a player is in. A wrong answer either shows admin mods to everyone or, on a
///     client that is told it no longer has them, removes them.
/// </summary>
public class PlayerGroupsTests : IDisposable
{
    private const string Alice = "aaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Bob = "bbbbbbbbbbbbbbbbbbbbbbbb";
    private const string Nobody = "cccccccccccccccccccccccc";

    private readonly string _root = Directory.CreateTempSubdirectory("narconet-players").FullName;
    private readonly CapturingLogger _log = new();
    private readonly PlayerGroups _groups;

    public PlayerGroupsTests()
    {
        _groups = new PlayerGroups(new FakePlayers(Alice, Bob), new FikaAdminList(_log, TestPaths.Stock(_root)));
    }

    public void Dispose()
    {
        Directory.Delete(_root, true);
        GC.SuppressFinalize(this);
    }

    private void WriteFika(string content)
    {
        string file = Path.Combine(_root, NarcoNetConstants.FikaServerSettings, "fika.jsonc");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }

    private static string FikaWith(params string[] admins) =>
        $$"""
          {
            // Fika writes comments into this file
            "server": { "adminIds": [{{string.Join(",", admins.Select(id => $"\"{id}\""))}}], },
          }
          """;

    private static NarcoNetConfig Config(params (string Name, ProfileOverride Profile)[] profiles) => new()
    {
        SyncPaths = [],
        Exclusions = [],
        Profiles = profiles.ToDictionary(p => p.Name, p => p.Profile, StringComparer.OrdinalIgnoreCase),
        ProfileOrder = [.. profiles.Select(p => p.Name)],
    };

    private static (string, ProfileOverride) FikaAdmins(string name = "admin") =>
        (name, new ProfileOverride { FikaAdmins = true });

    private static (string, ProfileOverride) With(string name, params string[] members) =>
        (name, new ProfileOverride { Members = [.. members] });

    [Fact]
    public void Finds_A_Member() =>
        Assert.Equal(new PlayerIdentity("admin", true), _groups.Identify(Alice, Config(With("admin", Alice.ToUpperInvariant()))));

    [Fact]
    public void Finds_A_Fika_Admin()
    {
        WriteFika(FikaWith(Alice.ToUpperInvariant()));

        Assert.Equal(new PlayerIdentity("admin", true), _groups.Identify(Alice, Config(FikaAdmins())));
        Assert.Equal(new PlayerIdentity(null, true), _groups.Identify(Bob, Config(FikaAdmins())));
    }

    [Fact]
    public void The_First_Group_In_The_File_Wins() =>
        Assert.Equal("second", _groups.Identify(Alice, Config(With("first", Bob), With("second", Alice), With("third", Alice))).Group);

    [Fact]
    public void An_Ordinary_Player_Is_Known() =>
        Assert.Equal(new PlayerIdentity(null, true), _groups.Identify(Bob, Config(With("admin", Alice))));

    [Theory]
    [InlineData("")]
    [InlineData(Nobody)]
    public void No_Id_Or_One_Without_A_Profile_Is_Unknown(string id) =>
        Assert.Equal(new PlayerIdentity(null, false), _groups.Identify(id, Config(With("admin", Nobody))));

    [Fact]
    public void Follows_A_Change_Of_Fikas_File()
    {
        WriteFika(FikaWith(Alice));
        Assert.Equal("admin", _groups.Identify(Alice, Config(FikaAdmins())).Group);

        WriteFika(FikaWith());
        Assert.Equal(new PlayerIdentity(null, true), _groups.Identify(Alice, Config(FikaAdmins())));
    }

    [Theory]
    [InlineData("{ server: ")]
    [InlineData("")]
    [InlineData("{ \"server\": { } }")]
    [InlineData("{ \"server\": { \"adminIds\": [ 5 ] } }")]
    [InlineData("[]")]
    public void A_Broken_File_Keeps_The_Last_List(string broken)
    {
        WriteFika(FikaWith(Alice));
        _groups.Identify(Alice, Config(FikaAdmins()));

        WriteFika(broken);

        Assert.Equal(new PlayerIdentity("admin", true), _groups.Identify(Alice, Config(FikaAdmins())));
        _groups.Identify(Alice, Config(FikaAdmins()));
        Assert.Single(_log.Warnings);
    }

    [Fact]
    public void Without_Any_Readable_List_Nobody_Is_Known_Except_Members()
    {
        WriteFika("{ server: ");
        NarcoNetConfig config = Config(("admin", new ProfileOverride { FikaAdmins = true, Members = [Alice] }));

        Assert.Equal(new PlayerIdentity("admin", true), _groups.Identify(Alice, config));
        Assert.Equal(new PlayerIdentity(null, false), _groups.Identify(Bob, config));
    }

    [Fact]
    public void A_Later_Group_Does_Not_Hide_That_Fikas_List_Is_Missing()
    {
        // Known as a tester would tell the client to remove the admin mods it may still be owed.
        WriteFika("{ server: ");

        Assert.Equal(new PlayerIdentity("testers", false), _groups.Identify(Alice, Config(FikaAdmins(), With("testers", Alice))));
    }

    [Fact]
    public void Fika_Is_Not_Read_When_No_Profile_Asks_For_It()
    {
        Assert.Equal(new PlayerIdentity(null, true), _groups.Identify(Alice, Config(With("vip", Bob))));
        Assert.Empty(_log.Warnings);
    }

    [Fact]
    public void A_Missing_File_Is_Reported_Once()
    {
        _groups.Identify(Alice, Config(FikaAdmins()));
        _groups.Identify(Bob, Config(FikaAdmins()));

        Assert.Single(_log.Warnings);
    }

    private sealed class FakePlayers(params string[] ids) : IPlayerDirectory
    {
        public bool Exists(string sessionId) => ids.Contains(sessionId);
    }

    private sealed class CapturingLogger : ILogger<FikaAdminList>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }
}
