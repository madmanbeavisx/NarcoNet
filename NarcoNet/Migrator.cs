using NarcoNet.Utilities;

using Newtonsoft.Json.Linq;

namespace NarcoNet;

public class Migrator(string baseDir)
{
    private string NarcoNetDir => Path.Combine(baseDir, "NarcoNet_Data");
    private string VersionPath => Path.Combine(NarcoNetDir, "Version.txt");
    private string NarcoNetPath => Path.Combine(baseDir, ".narconet");

    private List<string> CleanupFiles =>
    [
        NarcoNetPath, Path.Combine(baseDir, @"BepInEx\patchers\MadManBeavis-NarcoNet-Patcher.dll")
    ];

    private Version DetectPreviousVersion()
    {
        try
        {
            if (Directory.Exists(NarcoNetDir) && File.Exists(VersionPath))
            {
                return Version.Parse(File.ReadAllText(VersionPath));
            }

            if (File.Exists(NarcoNetPath))
            {
                JObject persist = JObject.Parse(File.ReadAllText(NarcoNetPath));
                if (persist.ContainsKey("version") && persist["version"] != null)
                {
                    return (persist["version"] ?? "0.0.0").Value<int>() switch
                    {
                        7 => Version.Parse("0.7.0"),
                        _ => Version.Parse("0.0.0")
                    };
                }
            }
        }
        catch (Exception e)
        {
            NarcoPlugin.Logger.LogWarning("Unable to read previous version data, cleaning up...");
            NarcoPlugin.Logger.LogWarning(e);
        }

        return Version.Parse("0.0.0");
    }

    private void Cleanup(Version pluginVersion)
    {
        if (Directory.Exists(NarcoNetDir))
        {
            Directory.Delete(NarcoNetDir, true);
        }

        foreach (string file in CleanupFiles.Where(File.Exists))
        {
            File.Delete(file);
        }

        Directory.CreateDirectory(NarcoNetDir);
        File.WriteAllText(VersionPath, pluginVersion.ToString());
    }

    public void TryMigrate(Version pluginVersion, List<SyncPath> syncPaths)
    {
        Version oldVersion = DetectPreviousVersion();

        if (oldVersion == Version.Parse("0.0.0"))
        {
            Cleanup(pluginVersion);
            return;
        }

        if (oldVersion < Version.Parse("0.8.0"))
        {
            Cleanup(pluginVersion);
            return;
        }

        if (oldVersion.Minor == pluginVersion.Minor && oldVersion != pluginVersion)
        {
            NarcoPlugin.Logger.LogWarning(
                "Previous version mismatch detected - may cause issues");
        }
    }
}
