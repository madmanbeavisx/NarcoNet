using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

using NarcoNet.Utilities;
using NarcoNet.Utilities.Settings;

namespace NarcoNet.Tests.Services;

/// <summary>How the plugin says who is playing, and what it reads from the answer.</summary>
public sealed class ServerModuleIdentityTests : IDisposable
{
    private const string PlayerId = "66f0123456789abcdef01234";

    private readonly HttpListener _listener = new();
    private readonly string _host;
    private readonly string _folder = Directory.CreateTempSubdirectory("narconet-module").FullName;
    private readonly ConcurrentQueue<(string Path, string? Cookie)> _requests = new();
    private readonly Dictionary<string, string> _headers = [];
    private string _answer = "[]";
    private int _status = 200;

    public ServerModuleIdentityTests()
    {
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            _host = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
        }

        _listener.Prefixes.Add(_host + "/");
        _listener.Start();
        _ = Task.Run(AnswerAsync);
    }

    public void Dispose()
    {
        _listener.Close();
        Directory.Delete(_folder, true);
    }

    private async Task AnswerAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            _requests.Enqueue((context.Request.RawUrl!, context.Request.Headers["Cookie"]));
            foreach ((string name, string value) in _headers)
            {
                context.Response.Headers[name] = value;
            }

            context.Response.StatusCode = _status;
            context.Response.OutputStream.Write(Encoding.UTF8.GetBytes(_answer));
            context.Response.Close();
        }
    }

    private ServerModule Module(string? playerId) => new("2.2.0", null, playerId) { Host = _host };

    [Fact]
    public async Task Sends_The_Player_Id_As_SPT_Does()
    {
        ServerModule module = Module(PlayerId);

        await module.GetListExclusions();
        await module.DownloadFile("a.txt", _folder, new SemaphoreSlim(1), CancellationToken.None);

        Assert.Equal(2, _requests.Count);
        Assert.All(_requests, request => Assert.Equal($"PHPSESSID={PlayerId}", request.Cookie));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Sends_No_Cookie_Without_An_Id(string? playerId)
    {
        await Module(playerId).GetListExclusions();

        Assert.Null(Assert.Single(_requests).Cookie);
    }

    [Fact]
    public async Task Reads_The_Player_And_Server_Headers()
    {
        _headers["narconet-player"] = "known";
        _headers["narconet-server-id"] = "11111111-1111-1111-1111-111111111111";
        ServerModule module = Module(PlayerId);

        await module.GetListExclusions();

        Assert.True(module.PlayerKnown);
        Assert.Equal("11111111-1111-1111-1111-111111111111", module.ServerId);
    }

    [Fact]
    public async Task A_Server_Without_The_Headers_Does_Not_Know_The_Player()
    {
        ServerModule module = Module(PlayerId);

        await module.GetListExclusions();

        Assert.False(module.PlayerKnown);
        Assert.Equal("", module.ServerId);
    }

    private const string OneRule =
        """{"format":1,"settings":[{"file":"a.cfg","section":"S","key":"K","value":"1","rule":"locked","round":1,"menu":"shown"}],"files":[]}""";

    [Fact]
    public async Task Reads_The_Settings()
    {
        _headers["narconet-settings"] = "known";
        _answer = OneRule;

        SettingRules? rules = await Module(PlayerId).GetSettings();

        Assert.Equal("/narconet/settings", Assert.Single(_requests).Path);
        Assert.Equal("K", Assert.Single(rules!.Settings).Key);
    }

    [Theory]
    [InlineData("unknown", OneRule)]
    [InlineData(null, OneRule)]
    [InlineData("known", "{\"format\":1")]
    [InlineData("known", "[]")]
    public async Task Unknown_Or_Damaged_Settings_Give_Null(string? header, string answer)
    {
        if (header is not null)
        {
            _headers["narconet-settings"] = header;
        }

        _answer = answer;

        Assert.Null(await Module(PlayerId).GetSettings());
    }

    [Fact]
    public async Task A_Server_Without_Settings_Gives_Null_And_Stays_Known()
    {
        ServerModule module = Module(PlayerId);
        _headers["narconet-server-id"] = "11111111-1111-1111-1111-111111111111";
        await module.GetListExclusions();
        _headers.Clear();
        _status = 404;

        Assert.Null(await module.GetSettings());
        Assert.Equal("11111111-1111-1111-1111-111111111111", module.ServerId);
    }

    [Theory]
    [InlineData("2.1.0", true)]
    [InlineData("2.2.0", false)]
    public void A_Client_That_Knows_No_Settings_Is_Too_Old(string version, bool expected) =>
        Assert.Equal(expected, ClientCompatibility.IsTooOld(version));
}
