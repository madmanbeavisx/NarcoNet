using System.Text.Json;

using NarcoNet.Services;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Installs from 1.3.0 and earlier have the compiled-in headless list baked into Exclusions.json.
///     The server's 'headless' profile owns those exclusions now, so that file is stale and would keep
///     excluding mods the profile wants synced. It is retired — but only when untouched, and nothing
///     writes it any more.
/// </summary>
public class HeadlessTemplateMigrationTests : IDisposable
{
    private readonly ClientInitializationService _service = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("narconet-exclusions").FullName;
    private readonly List<string> _retired = ["BepInEx/plugins/UiMod", "BepInEx/plugins/Other"];

    private string ExclusionsPath => Path.Combine(_dir, "Exclusions.json");

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private void WriteRetiredListVerbatim() =>
        File.WriteAllText(ExclusionsPath, JsonSerializer.Serialize(_retired));

    [Fact]
    public void A_File_Still_Holding_The_Retired_List_Is_Cleared()
    {
        WriteRetiredListVerbatim();

        List<string> result = _service.LoadLocalExclusions(ExclusionsPath, _retired);

        Assert.Empty(result);
        Assert.Empty(JsonSerializer.Deserialize<List<string>>(File.ReadAllText(ExclusionsPath))!);
    }

    [Fact]
    public void An_Edited_File_Is_Never_Touched()
    {
        // The admin's own entries outrank our migration, always.
        var edited = new List<string>(_retired) { "BepInEx/plugins/MyOwnChoice" };
        File.WriteAllText(ExclusionsPath, JsonSerializer.Serialize(edited));

        List<string> result = _service.LoadLocalExclusions(ExclusionsPath, _retired);

        Assert.Equal(3, result.Count);
        Assert.Contains("BepInEx/plugins/MyOwnChoice", result);
    }

    [Fact]
    public void A_File_Of_Purely_Local_Entries_Is_Kept()
    {
        // What the file is for now: exclusions specific to this one machine.
        var mine = new List<string> { "BepInEx/plugins/MyOwnChoice" };
        File.WriteAllText(ExclusionsPath, JsonSerializer.Serialize(mine));

        List<string> result = _service.LoadLocalExclusions(ExclusionsPath, _retired);

        Assert.Equal(mine, result);
    }

    [Fact]
    public void A_Missing_File_Is_Never_Created()
    {
        // The server's profile is the only source of headless exclusions, so writing a second,
        // compiled-in layer under it would be exactly the staleness this migration removes.
        List<string> result = _service.LoadLocalExclusions(ExclusionsPath, _retired);

        Assert.Empty(result);
        Assert.False(File.Exists(ExclusionsPath));
    }

    [Fact]
    public void The_Retired_List_Is_Only_A_Fingerprint_And_Is_Never_Returned()
    {
        // If it ever came back as exclusions it would be the old behaviour under a new name.
        WriteRetiredListVerbatim();

        Assert.Empty(_service.LoadLocalExclusions(ExclusionsPath, _retired));
        Assert.Empty(_service.LoadLocalExclusions(ExclusionsPath, _retired));
    }

    [Fact]
    public void A_Reordered_File_Is_Treated_As_Edited()
    {
        // Order is part of the fingerprint: anything but the exact list we wrote is the admin's.
        var reordered = new List<string> { _retired[1], _retired[0] };
        File.WriteAllText(ExclusionsPath, JsonSerializer.Serialize(reordered));

        List<string> result = _service.LoadLocalExclusions(ExclusionsPath, _retired);

        Assert.Equal(reordered, result);
    }
}
