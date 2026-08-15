using System.Text.Json;

using NarcoNet.Services;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Existing headless installs have the compiled-in exclusion template baked into Exclusions.json.
///     Once the server drives the client through a profile that file is stale, and would keep
///     excluding mods the admin's profile wants synced. It is retired — but only when untouched.
/// </summary>
public class HeadlessTemplateMigrationTests : IDisposable
{
    private readonly ClientInitializationService _service = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("narconet-exclusions").FullName;
    private readonly List<string> _template = ["BepInEx/plugins/UiMod", "BepInEx/plugins/Other"];

    private string ExclusionsPath => Path.Combine(_dir, "Exclusions.json");

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private void WriteTemplateVerbatim() =>
        File.WriteAllText(ExclusionsPath, JsonSerializer.Serialize(_template));

    [Fact]
    public void An_Untouched_Template_Is_Cleared_Once_The_Server_Supplies_A_Profile()
    {
        WriteTemplateVerbatim();

        List<string> result = _service.LoadLocalExclusions(ExclusionsPath, true, _template, serverProfileApplied: true);

        Assert.Empty(result);
        Assert.Empty(JsonSerializer.Deserialize<List<string>>(File.ReadAllText(ExclusionsPath))!);
    }

    [Fact]
    public void An_Edited_File_Is_Never_Touched()
    {
        // The admin's own entries outrank our migration, always.
        var edited = new List<string>(_template) { "BepInEx/plugins/MyOwnChoice" };
        File.WriteAllText(ExclusionsPath, JsonSerializer.Serialize(edited));

        List<string> result = _service.LoadLocalExclusions(ExclusionsPath, true, _template, serverProfileApplied: true);

        Assert.Equal(3, result.Count);
        Assert.Contains("BepInEx/plugins/MyOwnChoice", result);
    }

    [Fact]
    public void Without_A_Server_Profile_The_Template_Survives()
    {
        // Old server, or no profile configured: the compiled template is still the only source of
        // headless exclusions, so it must keep working exactly as before.
        WriteTemplateVerbatim();

        List<string> result = _service.LoadLocalExclusions(ExclusionsPath, true, _template, serverProfileApplied: false);

        Assert.Equal(_template, result);
        Assert.NotEmpty(JsonSerializer.Deserialize<List<string>>(File.ReadAllText(ExclusionsPath))!);
    }

    [Fact]
    public void A_Missing_File_Is_Not_Created_When_The_Server_Supplies_A_Profile()
    {
        // Writing the shipped template here would add a stale second layer under the server profile.
        List<string> result = _service.LoadLocalExclusions(ExclusionsPath, true, _template, serverProfileApplied: true);

        Assert.Empty(result);
        Assert.False(File.Exists(ExclusionsPath));
    }

    [Fact]
    public void A_Missing_File_Still_Gets_The_Template_Without_A_Server_Profile()
    {
        List<string> result = _service.LoadLocalExclusions(ExclusionsPath, true, _template, serverProfileApplied: false);

        Assert.Equal(_template, result);
        Assert.True(File.Exists(ExclusionsPath));
    }

    [Fact]
    public void A_Non_Headless_Client_Gets_No_File_And_No_Exclusions()
    {
        List<string> result = _service.LoadLocalExclusions(ExclusionsPath, false, _template, serverProfileApplied: false);

        Assert.Empty(result);
        Assert.False(File.Exists(ExclusionsPath));
    }
}
