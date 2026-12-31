using NarcoNet.Utilities.Settings;

namespace NarcoNet.Tests.Settings;

public class LaunchArgumentsTests
{
    private const string Player = "0123456789abcdef01234567";

    [Theory]
    [InlineData("-config={'BackendUrl':'https://1.2.3.4:6969','Version':'live','MatchingVersion':'live'}")]
    [InlineData("-config={\"BackendUrl\":\"https://1.2.3.4:6969\",\"Version\":\"live\"}")]
    [InlineData("-config={\"Version\": \"live\", \"BackendUrl\": \"https://1.2.3.4:6969/\"}")]
    [InlineData("-config={BackendUrl:https://1.2.3.4:6969,Version:live}")] // Windows takes double quotes out.
    public void Finds_The_Address_And_The_Player(string config)
    {
        LaunchArguments found = LaunchArguments.Read(["EscapeFromTarkov.exe", "-force-gfx-jobs", "native", $"-token={Player}", config]);
        Assert.Equal(new LaunchArguments("https://1.2.3.4:6969", Player), found);
    }

    [Theory]
    [InlineData("-token=", "-config=")]
    [InlineData("-config={}", "-tokens=x")]
    [InlineData("a", "b")]
    public void Without_Arguments_Nothing_Is_Known(string first, string second)
    {
        Assert.Equal(new LaunchArguments(null, null), LaunchArguments.Read([first, second]));
        Assert.Equal(new LaunchArguments(null, null), LaunchArguments.Read([]));
    }

    [Theory]
    [InlineData("HTTPS://Host/", "https://host:443")]
    [InlineData("https://host:443", "https://host:443")]
    [InlineData("https://host:6969", "https://host:6969")]
    [InlineData("https://host:6969/some/path", "https://host:6969")]
    [InlineData("1.2.3.4:6969", "https://1.2.3.4:6969")]
    [InlineData("localhost:6969", "https://localhost:6969")]
    [InlineData("https://[::1]:6969", "https://[::1]:6969")]
    [InlineData("http://host", "http://host:80")]
    [InlineData(" not an address ", "not an address")]
    public void Writes_An_Address_In_One_Way(string address, string expected) =>
        Assert.Equal(expected, LaunchArguments.Normalize(address));
}
