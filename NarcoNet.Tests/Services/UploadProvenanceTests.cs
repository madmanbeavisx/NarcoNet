using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     The record of which mod an uploaded file belonged to, for the files where nothing else can
///     say.
///
///     It is a hint, and hints go stale: an admin deletes a mod by hand, moves files about, or
///     unzips a newer version over an old one, and none of that goes through NarcoNet. So the
///     interesting behaviour is what it forgets, not what it remembers.
/// </summary>
public class UploadProvenanceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("narconet-provenance").FullName;

    private string RecordPath => Path.Combine(_root, "data", UploadProvenanceService.FileName);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private UploadProvenanceService New() =>
        new(NullLogger<UploadProvenanceService>.Instance) { RecordPath = RecordPath };

    private string ToDisk(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Puts a file where the reader will look for it, so 'exists' means what it says.</summary>
    private string Real(string relative, string content = "x")
    {
        string full = ToDisk(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);

        return relative;
    }

    private bool Exists(string relative) => File.Exists(ToDisk(relative));

    /// <summary>A real assembly, for the cases where naming depends on one declaring itself.</summary>
    private string Plugin(string relative)
    {
        string directory = AppContext.BaseDirectory;
        string? fixture = null;

        for (int up = 0; up < 8 && directory.Length > 0 && fixture == null; up++)
        {
            string candidate = Path.Combine(directory, "testdata", "sample-plugin.dll");
            fixture = File.Exists(candidate) ? candidate : null;
            directory = Path.GetDirectoryName(directory) ?? string.Empty;
        }

        string full = ToDisk(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.Copy(fixture!, full, overwrite: true);

        return relative;
    }

    private const string Stray = "EscapeFromTarkov_Data/Managed/Unity.VectorGraphics.dll";
    private const string PluginDll = "BepInEx/plugins/DynamicMaps/DynamicMaps.dll";

    [Fact]
    public void A_Stray_File_Is_Remembered_Under_The_Mod_The_Archive_Declared()
    {
        // Named by the plugin inside it rather than by the zip, so the inventory can attach the
        // strays to the mod they belong beside.
        Plugin(PluginDll);
        Real(Stray);

        UploadProvenanceService service = New();
        service.RecordUpload([PluginDll, Stray], "some-archive-1.4.zip", ToDisk);

        Assert.Equal("Enemy Markers", service.Reader(Exists)(Stray));
    }

    [Fact]
    public void An_Archive_That_Only_Writes_Into_Someone_Elses_Folder_Is_Named_After_Itself()
    {
        // A preset pack owns none of the folder it writes into. Naming it after that folder is how a
        // list ends up claiming SAIN shipped somebody else's presets.
        Plugin("BepInEx/plugins/SAIN/SAIN.dll");
        string preset = Real("BepInEx/plugins/SAIN/Presets/Custom/settings.json");

        UploadProvenanceService service = New();
        service.RecordUpload([preset], "sain-preset-pack.zip", ToDisk);

        Assert.Equal("sain-preset-pack", service.Reader(Exists)(preset));
    }

    [Fact]
    public void Every_File_An_Upload_Installed_Is_Kept()
    {
        // Not only the hard-to-place ones. An addon dropping files into its host's folder is placed
        // wrongly and confidently by inference, and the record is the only thing that knows better.
        Real(PluginDll);
        Real(Stray);

        UploadProvenanceService service = New();
        service.RecordUpload([PluginDll, Stray], "DynamicMaps-1.4.zip", ToDisk);

        Func<string, string?> reader = service.Reader(Exists);
        Assert.Equal("DynamicMaps-1.4", reader(PluginDll));
        Assert.Equal("DynamicMaps-1.4", reader(Stray));
    }

    [Fact]
    public void An_Archive_With_No_Identifiable_Mod_Falls_Back_To_Its_Own_Name()
    {
        Real(Stray);

        UploadProvenanceService service = New();
        service.RecordUpload([Stray], "loose-assemblies-2.0.7z", ToDisk);

        Assert.Equal("loose-assemblies-2.0", service.Reader(Exists)(Stray));
    }

    [Fact]
    public void An_Archive_That_Installed_Nothing_Records_Nothing()
    {
        New().RecordUpload([], "empty.zip", ToDisk);

        Assert.False(File.Exists(RecordPath));
    }

    [Fact]
    public void The_Record_Survives_A_Restart()
    {
        Real(PluginDll);
        Real(Stray);
        New().RecordUpload([PluginDll, Stray], "DynamicMaps-1.4.zip", ToDisk);

        Assert.Equal("DynamicMaps-1.4", New().Reader(Exists)(Stray));
    }

    [Fact]
    public void An_Admin_Deleting_A_File_By_Hand_Is_Forgotten()
    {
        Real(PluginDll);
        Real(Stray);
        New().RecordUpload([PluginDll, Stray], "DynamicMaps-1.4.zip", ToDisk);

        File.Delete(ToDisk(Stray));

        Assert.Null(New().Reader(Exists)(Stray));
    }

    [Fact]
    public void Forgetting_Is_Written_Back_Rather_Than_Rediscovered_Every_Time()
    {
        Real(PluginDll);
        Real(Stray);
        New().RecordUpload([PluginDll, Stray], "DynamicMaps-1.4.zip", ToDisk);

        File.Delete(ToDisk(Stray));
        New().Reader(Exists);

        // Otherwise the record only grows, and every read pays for entries about nothing.
        Assert.DoesNotContain("VectorGraphics", File.ReadAllText(RecordPath), StringComparison.Ordinal);
    }

    [Fact]
    public void A_Later_Archive_Takes_Over_The_Files_It_Overwrites()
    {
        Real(PluginDll);
        Real(Stray);

        UploadProvenanceService service = New();
        service.RecordUpload([PluginDll, Stray], "DynamicMaps-1.4.zip", ToDisk);

        // A different mod ships the same Unity assembly and installs over it, alongside its own
        // plugin — which is what names the archive.
        string other = Real("BepInEx/plugins/OtherMod/OtherMod.dll");
        service.RecordUpload([other, Stray], "other-mod.zip", ToDisk);

        // Nothing in it declares itself, so it is named after the archive — and it still takes the
        // shared assembly over.
        Assert.Equal("other-mod", service.Reader(Exists)(Stray));
    }

    [Fact]
    public void A_File_Nobody_Recorded_Is_Owned_By_Nobody()
    {
        Assert.Null(New().Reader(Exists)("BepInEx/config/never-uploaded.cfg"));
    }

    [Fact]
    public void A_Record_That_Cannot_Be_Read_Costs_The_Hint_And_Nothing_Else()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(RecordPath)!);
        File.WriteAllText(RecordPath, "{ not json at all");

        // A hint that cannot be read is a hint nobody had; it must not fail the request that wanted it.
        Assert.Null(New().Reader(Exists)(Stray));
    }

    [Fact]
    public void No_Record_Path_Is_Not_An_Error()
    {
        // Before startup has said where the data folder is.
        var service = new UploadProvenanceService(NullLogger<UploadProvenanceService>.Instance);

        service.RecordUpload([Stray], "whatever.zip", ToDisk);

        Assert.Null(service.Reader(Exists)(Stray));
    }

    [Fact]
    public void A_Half_Written_Record_Is_Never_Left_Behind()
    {
        Real(PluginDll);
        Real(Stray);
        New().RecordUpload([PluginDll, Stray], "DynamicMaps-1.4.zip", ToDisk);

        // Written beside and moved over, so a kill mid-write leaves the old record rather than half
        // of a new one.
        Assert.False(File.Exists(RecordPath + NarcoNetConstants.PartExtension));
    }
}
