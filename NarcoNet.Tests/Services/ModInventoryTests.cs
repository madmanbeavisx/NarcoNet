using System.Text.Json;

using NarcoNet.Server.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     Turning the flat list of served files into the mods a player would recognise.
///
///     All of it is inference from directory layout, because nothing on disk says which files belong
///     together. These pin both halves of that: the shapes it gets right, and the ones it refuses to
///     guess at.
/// </summary>
public class ModInventoryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-inventory").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private string ToDisk(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Puts a file on disk as well as in the listing, for the readers that open them.</summary>
    private ModFileEntry Real(string path, string content)
    {
        string full = ToDisk(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);

        return new ModFileEntry(path, content.Length);
    }

    private ModFileEntry Package(string path, string name, string version) =>
        Real(path, JsonSerializer.Serialize(new { name, version }));

    /// <summary>The committed plugin, copied wherever a test needs a real assembly to read.</summary>
    private ModFileEntry Plugin(string path)
    {
        string source = Fixture("sample-plugin.dll");
        string full = ToDisk(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.Copy(source, full, overwrite: true);

        return new ModFileEntry(path, new FileInfo(full).Length);
    }

    private static string Fixture(string name)
    {
        string directory = AppContext.BaseDirectory;

        for (int up = 0; up < 8 && directory.Length > 0; up++)
        {
            string candidate = Path.Combine(directory, "testdata", name);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = Path.GetDirectoryName(directory) ?? string.Empty;
        }

        throw new FileNotFoundException($"testdata/{name} was not found above the test output.");
    }

    private static ModFileEntry Listed(string path, long size = 1024) => new(path, size);

    private IReadOnlyList<InstalledMod> Build(
        IEnumerable<ModFileEntry> files, Func<string, string?>? provenance = null) =>
        ModInventory.Build(files, ToDisk, provenance);

    [Fact]
    public void A_Plugin_Folder_Is_A_Mod_Named_By_Its_Attribute()
    {
        // Not by its folder, which is the whole reason the DLL is read.
        InstalledMod mod = Assert.Single(Build(
        [
            Plugin("BepInEx/plugins/some-folder-name/whatever.dll"),
            Listed("BepInEx/plugins/some-folder-name/config.json"),
        ]));

        Assert.Equal("Enemy Markers", mod.Name);
        Assert.Equal("1.4.0", mod.Version);
        Assert.Equal(ModKind.Client, mod.Kind);
        Assert.Equal(2, mod.Files.Count);
    }

    [Fact]
    public void A_Folder_Whose_Dll_Says_Nothing_Falls_Back_To_The_Folder_Name()
    {
        InstalledMod mod = Assert.Single(Build([Real("BepInEx/plugins/QuietMod/QuietMod.dll", "not an assembly")]));

        Assert.Equal("QuietMod", mod.Name);
        Assert.Null(mod.Version);
    }

    [Fact]
    public void A_Single_Loose_Dll_Is_Its_Own_Mod()
    {
        // Plenty of plugins ship as one file with no folder.
        InstalledMod mod = Assert.Single(Build([Plugin("BepInEx/plugins/Standalone.dll")]));

        Assert.Equal("Enemy Markers", mod.Name);
        Assert.Equal(ModKind.Client, mod.Kind);
    }

    [Fact]
    public void A_Loose_File_That_Is_Not_An_Assembly_Belongs_To_Nothing()
    {
        InstalledMod mod = Assert.Single(Build([Listed("BepInEx/plugins/stray-notes.txt")]));

        Assert.Equal(ModKind.Unattributed, mod.Kind);
        Assert.Equal(ModInventory.UnattributedId, mod.Id);
    }

    [Fact]
    public void A_Server_Mod_Takes_Its_Name_And_Version_From_Its_Package()
    {
        InstalledMod mod = Assert.Single(Build(
        [
            Package("SPT_Runtime/user/mods/some-folder/package.json", "SPT-Realism", "4.0.2"),
            Listed("SPT_Runtime/user/mods/some-folder/src/mod.js"),
        ]));

        Assert.Equal("SPT-Realism", mod.Name);
        Assert.Equal("4.0.2", mod.Version);
        Assert.Equal(ModKind.Server, mod.Kind);
    }

    [Fact]
    public void A_Server_Mod_With_A_Broken_Package_Is_Still_A_Mod()
    {
        InstalledMod mod = Assert.Single(Build([Real("SPT_Runtime/user/mods/Broken/package.json", "{ not json")]));

        Assert.Equal("Broken", mod.Name);
        Assert.Null(mod.Version);
    }

    [Fact]
    public void The_Same_Folder_Name_In_Both_Roots_Is_One_Mixed_Mod()
    {
        // The one cross-root link that is convention rather than guesswork.
        InstalledMod mod = Assert.Single(Build(
        [
            Plugin("BepInEx/plugins/Fika/Fika.Core.dll"),
            Package("SPT_Runtime/user/mods/Fika/package.json", "fika-server", "1.1.7"),
        ]));

        Assert.Equal(ModKind.Mixed, mod.Kind);
        Assert.Equal(2, mod.Files.Count);

        // Both halves, each from its own source. They are versioned independently.
        Assert.Equal("1.4.0", mod.ClientVersion);
        Assert.Equal("1.1.7", mod.ServerVersion);

        // And the plugin's leads, because that is the one players quote at each other.
        Assert.Equal("1.4.0", mod.Version);
    }

    [Fact]
    public void A_Mixed_Mod_Whose_Halves_Disagree_Reports_Both()
    {
        // The case this exists for: a client half updated and a server half that was not, which is
        // otherwise diagnosed by an evening of guessing.
        InstalledMod mod = Assert.Single(Build(
        [
            Plugin("BepInEx/plugins/Fika/Fika.Core.dll"),
            Package("SPT_Runtime/user/mods/Fika/package.json", "fika-server", "1.1.6"),
        ]));

        Assert.NotEqual(mod.ClientVersion, mod.ServerVersion);
        Assert.Equal("1.4.0", mod.ClientVersion);
        Assert.Equal("1.1.6", mod.ServerVersion);
    }

    [Fact]
    public void A_Client_Mod_Has_No_Server_Version_To_Report()
    {
        InstalledMod mod = Assert.Single(Build([Plugin("BepInEx/plugins/Solo/Solo.dll")]));

        Assert.Equal("1.4.0", mod.ClientVersion);
        Assert.Null(mod.ServerVersion);
    }

    [Fact]
    public void A_Server_Mod_Has_No_Client_Version_To_Report()
    {
        InstalledMod mod = Assert.Single(Build(
            [Package("SPT_Runtime/user/mods/Solo/package.json", "Solo", "2.0.0")]));

        Assert.Null(mod.ClientVersion);
        Assert.Equal("2.0.0", mod.ServerVersion);
    }

    [Fact]
    public void A_Mixed_Mod_Falls_Back_To_Its_Server_Half_For_A_Version()
    {
        InstalledMod mod = Assert.Single(Build(
        [
            Real("BepInEx/plugins/Fika/Fika.Core.dll", "not an assembly"),
            Package("SPT_Runtime/user/mods/Fika/package.json", "fika-server", "1.1.7"),
        ]));

        Assert.Equal(ModKind.Mixed, mod.Kind);

        // Nothing to read from the client half, so the server's is what there is.
        Assert.Null(mod.ClientVersion);
        Assert.Equal("1.1.7", mod.ServerVersion);
        Assert.Equal("1.1.7", mod.Version);
    }

    [Fact]
    public void Different_Folder_Names_Stay_Two_Mods()
    {
        // Matching loosely would invent relationships that are not there.
        IReadOnlyList<InstalledMod> mods = Build(
        [
            Real("BepInEx/plugins/ClientThing/ClientThing.dll", "x"),
            Package("SPT_Runtime/user/mods/ServerThing/package.json", "ServerThing", "1.0.0"),
        ]);

        Assert.Equal(2, mods.Count);
        Assert.DoesNotContain(mods, mod => mod.Kind == ModKind.Mixed);
    }

    [Fact]
    public void A_Patcher_Is_A_Mod_Too()
    {
        InstalledMod mod = Assert.Single(Build([Plugin("BepInEx/patchers/SomePatcher.dll")]));

        Assert.Equal(ModKind.Client, mod.Kind);
    }

    [Fact]
    public void Assemblies_Beside_The_Games_Own_Belong_To_Nothing()
    {
        // The DynamicMaps case: nothing on disk links these to the plugin folder that needs them.
        IReadOnlyList<InstalledMod> mods = Build(
        [
            Plugin("BepInEx/plugins/mpstark-dynamicmaps/DynamicMaps.dll"),
            Listed("EscapeFromTarkov_Data/Managed/Unity.VectorGraphics.dll"),
            Listed("EscapeFromTarkov_Data/Managed/Unity.InternalAPIEngineBridge.003.dll"),
        ]);

        Assert.Equal(2, mods.Count);

        InstalledMod other = mods.Single(mod => mod.Kind == ModKind.Unattributed);
        Assert.Equal("Other synced files", other.Name);
        Assert.Equal(2, other.Files.Count);
    }

    [Fact]
    public void Config_Files_Belong_To_Nothing()
    {
        InstalledMod mod = Assert.Single(Build([Listed("BepInEx/config/SomeMod.cfg")]));

        Assert.Equal(ModKind.Unattributed, mod.Kind);
    }

    [Fact]
    public void Provenance_Rescues_Files_That_Group_Into_Nothing()
    {
        IReadOnlyList<InstalledMod> mods = Build(
            [Listed("EscapeFromTarkov_Data/Managed/Unity.VectorGraphics.dll")],
            _ => "DynamicMaps");

        InstalledMod mod = Assert.Single(mods);
        Assert.Equal("DynamicMaps", mod.Name);
        Assert.DoesNotContain(mods, m => m.Id == ModInventory.UnattributedId);
    }

    [Fact]
    public void Provenance_Attaches_To_The_Mod_The_Same_Upload_Installed()
    {
        // Rather than sitting beside it as a second entry with the same name.
        IReadOnlyList<InstalledMod> mods = Build(
        [
            Plugin("BepInEx/plugins/DynamicMaps/DynamicMaps.dll"),
            Listed("EscapeFromTarkov_Data/Managed/Unity.VectorGraphics.dll"),
        ],
            path => path.StartsWith("EscapeFromTarkov_Data", StringComparison.Ordinal) ? "Enemy Markers" : null);

        InstalledMod mod = Assert.Single(mods);
        Assert.Equal(2, mod.Files.Count);
    }

    [Fact]
    public void What_An_Upload_Recorded_Beats_What_The_Folder_Suggests()
    {
        // The record is knowledge, the folder is a guess. An addon dropping files into its host's
        // folder is exactly the case where the guess is wrong and confidently so.
        IReadOnlyList<InstalledMod> mods = Build(
            [Plugin("BepInEx/plugins/SAIN/SomeAddon.dll")],
            _ => "SAIN Preset Pack");

        InstalledMod mod = Assert.Single(mods);
        Assert.Equal("SAIN Preset Pack", mod.Name);
        Assert.Equal(Attribution.Recorded, mod.Attribution);
    }

    [Fact]
    public void A_Preset_Addon_Does_Not_Look_Like_Its_Host_Shipped_It()
    {
        // The case that decided this: a preset pack adds JSON into SAIN's own folder, and a list
        // built from folders would tell an admin SAIN shipped them.
        IReadOnlyList<InstalledMod> mods = Build(
        [
            Plugin("BepInEx/plugins/SAIN/SAIN.dll"),
            Listed("BepInEx/plugins/SAIN/Presets/Custom/settings.json"),
        ],
            path => path.Contains("Presets", StringComparison.Ordinal) ? "SAIN Preset Pack" : null);

        Assert.Equal(2, mods.Count);

        InstalledMod pack = mods.Single(mod => mod.Name == "SAIN Preset Pack");
        Assert.Equal(Attribution.Recorded, pack.Attribution);
        Assert.Single(pack.Files);

        // And SAIN keeps only what is actually SAIN's.
        InstalledMod sain = mods.Single(mod => mod.Name == "Enemy Markers");
        Assert.Single(sain.Files);
        Assert.Equal(Attribution.Inferred, sain.Attribution);
    }

    [Fact]
    public void Two_Attributed_Assemblies_In_One_Folder_Are_Two_Mods()
    {
        // BepInEx loads attributes, not folders. An addon built on a host installs beside it and is
        // its own plugin as far as the game is concerned.
        IReadOnlyList<InstalledMod> mods = Build(
        [
            Plugin("BepInEx/plugins/SAIN/SAIN.dll"),
            Real("BepInEx/plugins/SAIN/Companion.dll", "not an assembly"),
            Listed("BepInEx/plugins/SAIN/BotTypes.json"),
        ]);

        // The one that reads as a plugin is named by its attribute; the folder's other files go to
        // the mod the folder is named after.
        Assert.Contains(mods, mod => mod.Name == "Enemy Markers");
    }

    [Fact]
    public void A_Mod_Nobody_Recorded_Says_It_Was_Worked_Out()
    {
        InstalledMod mod = Assert.Single(Build([Plugin("BepInEx/plugins/Mod/Mod.dll")]));

        Assert.Equal(Attribution.Inferred, mod.Attribution);
    }

    [Fact]
    public void A_Mod_Added_To_By_Hand_Says_So()
    {
        // Installed through NarcoNet, then a file copied in beside it. Neither wholly known nor
        // wholly guessed, and worth saying rather than rounding to either.
        IReadOnlyList<InstalledMod> mods = Build(
        [
            Plugin("BepInEx/plugins/Mod/Mod.dll"),
            Listed("BepInEx/plugins/Mod/added-by-hand.json"),
        ],
            path => path.EndsWith(".dll", StringComparison.Ordinal) ? "Enemy Markers" : null);

        InstalledMod mod = Assert.Single(mods);
        Assert.Equal(Attribution.Partial, mod.Attribution);
        Assert.Equal(2, mod.Files.Count);
    }

    [Fact]
    public void Mods_Come_Back_In_A_Stable_Order()
    {
        IReadOnlyList<InstalledMod> mods = Build(
        [
            Real("BepInEx/plugins/Zulu/Zulu.dll", "x"),
            Real("BepInEx/plugins/Alpha/Alpha.dll", "x"),
            Listed("BepInEx/config/stray.cfg"),
        ]);

        Assert.Equal(["Alpha", "Zulu"], mods.Where(m => m.Kind != ModKind.Unattributed).Select(m => m.Name));

        // The catch-all sits at the end, where it reads as a footnote rather than a mod.
        Assert.Equal(ModKind.Unattributed, mods[^1].Kind);
    }

    [Fact]
    public void A_Mods_Size_Is_Its_Files()
    {
        InstalledMod mod = Assert.Single(Build(
            [Listed("BepInEx/plugins/Mod/a.txt", 100), Listed("BepInEx/plugins/Mod/b.txt", 250)]));

        Assert.Equal(350, mod.Size);
    }

    [Fact]
    public void Nothing_Served_Means_No_Mods()
    {
        Assert.Empty(Build([]));
    }
}
