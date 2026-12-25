using System.Text.Json;

using NarcoNet.Utilities;

namespace NarcoNet.Tests.Unit;

/// <summary>
///     The client's JSON reader. It replaced Newtonsoft's, so it has to read what that one wrote and
///     what players were able to get away with in a file they edit by hand.
/// </summary>
public class JsonTests
{
    [Fact]
    public void An_Exclusions_File_With_Comments_And_A_Trailing_Comma_Still_Reads()
    {
        List<string> exclusions = Json.Deserialize<List<string>>("""
            [
              // my own mod
              "BepInEx/plugins/Mine",
            ]
            """);

        Assert.Equal(["BepInEx/plugins/Mine"], exclusions);
    }

    [Theory]
    [InlineData("""{"DirectoriesToCreate":["a"],"FilesToRemove":["b"],"Exclusions":["c"],"IsEmpty":false}""")]
    [InlineData("""{"DirectoriesToCreate":["a"],"FilesToRemove":["b"],"Exclusions":["c"]}""")]
    public void A_Manifest_Staged_By_An_Older_Client_Still_Reads(string json)
    {
        PendingUpdateManifest manifest = Json.Deserialize<PendingUpdateManifest>(json);

        Assert.Equal(["a"], manifest.DirectoriesToCreate);
        Assert.Equal(["b"], manifest.FilesToRemove);
        Assert.Equal(["c"], manifest.Exclusions);
    }

    [Fact]
    public void The_Servers_Camel_Case_Records_Fill_Their_Positional_Properties()
    {
        SyncPath path = Assert.Single(Json.Deserialize<List<SyncPath>>(
            """[{"path":"BepInEx/plugins","name":"Plugins","enabled":false,"enforced":true,"restartRequired":false}]"""));

        Assert.Equal("BepInEx/plugins", path.Path);
        Assert.Equal("Plugins", path.Name);
        Assert.False(path.Enabled);
        Assert.True(path.Enforced);
        Assert.False(path.RestartRequired);

        Dictionary<string, Dictionary<string, ModFile>> hashes =
            Json.Deserialize<Dictionary<string, Dictionary<string, ModFile>>>(
                """{"BepInEx/plugins":{"BepInEx/plugins/a.dll":{"hash":"abc","directory":false}}}""");

        Assert.Equal(new ModFile("abc"), hashes["BepInEx/plugins"]["BepInEx/plugins/a.dll"]);
    }

    [Fact]
    public void A_Sync_Path_That_Leaves_Fields_Out_Gets_Their_Defaults()
    {
        SyncPath path = Json.Deserialize<SyncPath>("""{"path":"BepInEx/plugins"}""");

        Assert.Equal("BepInEx/plugins", path.Name);
        Assert.True(path.Enabled);
        Assert.True(path.RestartRequired);
    }

    [Fact]
    public void The_Installed_Record_Keeps_The_Name_The_Standalone_Client_Reads()
    {
        var record = new InstalledFiles();
        record.Set("BepInEx/plugins", ["b.dll", "a.dll"]);

        Assert.Equal("""{"paths":{"BepInEx/plugins":["a.dll","b.dll"]}}""", Json.Serialize(record));
    }

    [Fact]
    public void A_Bare_Null_Is_An_Error_Rather_Than_A_Null_Reference_Later()
    {
        Assert.Throws<JsonException>(() => Json.Deserialize<List<string>>("null"));
    }
}
