using BepInEx.Configuration;

using NarcoNet.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     F12 toggles are stored under a sync path, not under its name.
///
///     A name is server config an admin can edit whenever they like, so keying on it meant renaming
///     an entry reset that toggle for every player and orphaned the old line. Changing the key
///     without carrying values across would be that same reset, once, for everybody — so these two
///     things are one change and are tested together.
/// </summary>
public class ToggleBindingTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("narconet-toggles").FullName;
    private readonly List<string> _reported = [];

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private string CfgPath => Path.Combine(_dir, "narconet.cfg");

    private ConfigFile NewConfig() => new(CfgPath, saveOnInit: false);

    /// <summary>A config file as a previous launch would have left it, keyed by name.</summary>
    private void WriteLegacyConfig(string nameKey, bool value) =>
        File.WriteAllText(CfgPath, $"""
                                    [Synced Paths]

                                    ## Should the mod attempt to sync files from something
                                    # Setting type: Boolean
                                    # Default value: true
                                    {nameKey} = {value.ToString().ToLowerInvariant()}

                                    """);

    private static SyncPath Named(string path, string name) => new(Path: path, Name: name);

    /// <summary>
    ///     The one case the carry-over cannot rescue, recorded so it is a known limit rather than a
    ///     surprise: if the admin renames a path in the same step that moves the key to the path,
    ///     the saved line is under a name nothing now refers to, and there is no way to tell which
    ///     path it belonged to. That player gets the default once. Every rename after this is free,
    ///     which is the point.
    /// </summary>
    [Fact]
    public void ARenameDuringTheUpgradeItself_FallsBackToTheDefault()
    {
        WriteLegacyConfig("Optional: Graphics mods", false);

        ConfigFile config = NewConfig();
        SyncPath renamed = Named("BepInEx/plugins/HollywoodGraphics", "Optional: Eye candy");

        Dictionary<string, bool> carried = ToggleBinding.CarryOver(config, [renamed], _reported.Add);
        ConfigEntry<bool> entry = ToggleBinding.Bind(config, renamed, carried, installedLocally: false);

        Assert.Empty(carried);
        Assert.True(entry.Value);
    }

    [Fact]
    public void APathWhoseNameDidNotChange_KeepsTheChoice()
    {
        WriteLegacyConfig("Optional: Eye candy", false);

        ConfigFile config = NewConfig();
        SyncPath path = Named("BepInEx/plugins/HollywoodGraphics", "Optional: Eye candy");

        Dictionary<string, bool> carried = ToggleBinding.CarryOver(config, [path], _reported.Add);
        ConfigEntry<bool> entry = ToggleBinding.Bind(config, path, carried, installedLocally: false);

        Assert.False(entry.Value);
        Assert.Contains(_reported, message => message.Contains("was kept", StringComparison.Ordinal));
    }

    [Fact]
    public void TheToggleIsStoredUnderThePath()
    {
        ConfigFile config = NewConfig();
        SyncPath path = Named("BepInEx/plugins/HollywoodGraphics", "Optional: Eye candy");

        ToggleBinding.Bind(config, path, [], installedLocally: false);

        Assert.True(config.TryGetEntry(
            new ConfigDefinition("Synced Paths", "BepInEx/plugins/HollywoodGraphics"),
            out ConfigEntry<bool> _));
    }

    [Fact]
    public void ARenameAfterTheCarryOver_DoesNotResetAnything()
    {
        // The point of the whole change: once stored by path, the label can move freely.
        ConfigFile first = NewConfig();
        SyncPath before = Named("BepInEx/plugins/HollywoodGraphics", "Optional: Eye candy");
        ToggleBinding.Bind(first, before, [], installedLocally: false).Value = false;
        first.Save();

        ConfigFile second = NewConfig();
        SyncPath after = Named("BepInEx/plugins/HollywoodGraphics", "Totally different label");

        Dictionary<string, bool> carried = ToggleBinding.CarryOver(second, [after], _reported.Add);
        ConfigEntry<bool> entry = ToggleBinding.Bind(second, after, carried, installedLocally: false);

        Assert.False(entry.Value);
    }

    [Fact]
    public void AChoiceAlreadyStoredByPath_IsNotOverwrittenByAStaleNameEntry()
    {
        File.WriteAllText(CfgPath, """
                                   [Synced Paths]
                                   BepInEx/plugins/HollywoodGraphics = true
                                   Optional: Eye candy = false

                                   """);

        ConfigFile config = NewConfig();
        SyncPath path = Named("BepInEx/plugins/HollywoodGraphics", "Optional: Eye candy");

        Dictionary<string, bool> carried = ToggleBinding.CarryOver(config, [path], _reported.Add);

        Assert.Empty(carried);
        Assert.True(ToggleBinding.Bind(config, path, carried, installedLocally: false).Value);
    }

    [Fact]
    public void APathWithNoNameOfItsOwn_CarriesNothing()
    {
        // SyncPath defaults Name to Path, so the two keys are the same and there is no rename.
        File.WriteAllText(CfgPath, """
                                   [Synced Paths]
                                   BepInEx/plugins = false

                                   """);

        ConfigFile config = NewConfig();
        SyncPath path = new(Path: "BepInEx/plugins");

        Assert.Empty(ToggleBinding.CarryOver(config, [path], _reported.Add));
        Assert.False(ToggleBinding.Bind(config, path, [], installedLocally: false).Value);
    }

    [Fact]
    public void NoConfigFileYet_CarriesNothingAndSaysNothing()
    {
        ConfigFile config = NewConfig();

        Assert.Empty(ToggleBinding.CarryOver(config, [Named("BepInEx/plugins", "Plugins")], _reported.Add));
        Assert.Empty(_reported);
    }

    [Theory]
    [InlineData("[Synced Paths]\nBepInEx/plugins = true\n", "BepInEx/plugins")]
    [InlineData("[General]\nSomething = true\n\n[Synced Paths]\nBepInEx/config = false\n", "BepInEx/config")]
    public void SavedKeys_ReadsOnlyTheSection(string text, string expected)
    {
        HashSet<string> keys = ToggleBinding.SavedKeys(text, "Synced Paths");

        Assert.Equal([expected], keys);
    }

    [Fact]
    public void SavedKeys_IgnoresCommentsAndOtherSections()
    {
        HashSet<string> keys = ToggleBinding.SavedKeys("""
                                                       [General]
                                                       Delete Removed Files = true

                                                       [Synced Paths]
                                                       ## a description
                                                       # Setting type: Boolean
                                                       BepInEx/plugins = true
                                                       """, "Synced Paths");

        Assert.Equal(["BepInEx/plugins"], keys);
    }
}
