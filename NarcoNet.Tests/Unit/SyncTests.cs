using System.Text.RegularExpressions;

using NarcoNet.Utilities;

namespace NarcoNet.Tests.Unit;

using SyncPathModFiles = Dictionary<string, Dictionary<string, ModFile>>;

public class SyncTests
{
    [Fact]
    public void GetAddedFiles_Should_Exclude_Directories()
    {
        // Arrange
        var syncPaths = new List<SyncPath>
        {
            new(Path: "BepInEx/plugins", Name: "Plugins", Enabled: true, Enforced: false)
        };

        var localModFiles = new SyncPathModFiles
        {
            ["BepInEx/plugins"] = new Dictionary<string, ModFile>()
        };

        var remoteModFiles = new SyncPathModFiles
        {
            ["BepInEx/plugins"] = new Dictionary<string, ModFile>
            {
                ["BepInEx/plugins/file.dll"] = new ModFile("hash123", Directory: false),
                ["BepInEx/plugins/Scripts"] = new ModFile("", Directory: true),
                ["BepInEx/plugins/another.dll"] = new ModFile("hash456", Directory: false)
            }
        };

        // Act
        var addedFiles = Sync.GetAddedFiles(syncPaths, localModFiles, remoteModFiles);

        // Assert
        Assert.Equal(2, addedFiles["BepInEx/plugins"].Count);
        Assert.Contains("BepInEx/plugins/file.dll", addedFiles["BepInEx/plugins"]);
        Assert.Contains("BepInEx/plugins/another.dll", addedFiles["BepInEx/plugins"]);
        Assert.DoesNotContain("BepInEx/plugins/Scripts", addedFiles["BepInEx/plugins"]);
    }

    [Fact]
    public void GetUpdatedFiles_Should_Exclude_Directories()
    {
        // Arrange
        var syncPaths = new List<SyncPath>
        {
            new(Path: "BepInEx/plugins", Name: "Plugins", Enabled: true, Enforced: false)
        };

        var localModFiles = new SyncPathModFiles
        {
            ["BepInEx/plugins"] = new Dictionary<string, ModFile>
            {
                ["BepInEx/plugins/file.dll"] = new ModFile("oldhash", Directory: false),
                ["BepInEx/plugins/config"] = new ModFile("", Directory: true)
            }
        };

        var remoteModFiles = new SyncPathModFiles
        {
            ["BepInEx/plugins"] = new Dictionary<string, ModFile>
            {
                ["BepInEx/plugins/file.dll"] = new ModFile("newhash", Directory: false),
                ["BepInEx/plugins/config"] = new ModFile("", Directory: true)
            }
        };

        // Act
        var updatedFiles = Sync.GetUpdatedFiles(syncPaths, localModFiles, remoteModFiles);

        // Assert
        Assert.Single(updatedFiles["BepInEx/plugins"]);
        Assert.Contains("BepInEx/plugins/file.dll", updatedFiles["BepInEx/plugins"]);
        Assert.DoesNotContain("BepInEx/plugins/config", updatedFiles["BepInEx/plugins"]);
    }

    /// <summary>
    ///     An empty hash means the server could not read the file. There is nothing to compare
    ///     against, so the local copy is left as it is and the file is not downloaded again on
    ///     every sync.
    /// </summary>
    [Fact]
    public void Files_The_Server_Could_Not_Read_Are_Left_Alone()
    {
        var syncPaths = new List<SyncPath>
        {
            new(Path: "BepInEx/plugins", Name: "Plugins", Enabled: true, Enforced: false)
        };

        var localModFiles = new SyncPathModFiles
        {
            ["BepInEx/plugins"] = new Dictionary<string, ModFile>
            {
                ["BepInEx/plugins/live.db"] = new ModFile("localhash", Directory: false)
            }
        };

        var remoteModFiles = new SyncPathModFiles
        {
            ["BepInEx/plugins"] = new Dictionary<string, ModFile>
            {
                ["BepInEx/plugins/live.db"] = new ModFile("", Directory: false),
                ["BepInEx/plugins/locked.db"] = new ModFile("", Directory: false)
            }
        };

        var addedFiles = Sync.GetAddedFiles(syncPaths, localModFiles, remoteModFiles);
        var updatedFiles = Sync.GetUpdatedFiles(syncPaths, localModFiles, remoteModFiles);
        var removedFiles = Sync.GetRemovedFiles(syncPaths, localModFiles, remoteModFiles);

        Assert.Empty(addedFiles["BepInEx/plugins"]);
        Assert.Empty(updatedFiles["BepInEx/plugins"]);
        Assert.Empty(removedFiles["BepInEx/plugins"]);
    }

    [Fact]
    public void GetCreatedDirectories_Should_Only_Include_Directories()
    {
        // Arrange
        string basePath = Directory.GetCurrentDirectory();
        var syncPaths = new List<SyncPath>
        {
            new(Path: "BepInEx/plugins", Name: "Plugins", Enabled: true, Enforced: false)
        };

        var localModFiles = new SyncPathModFiles
        {
            ["BepInEx/plugins"] = new Dictionary<string, ModFile>()
        };

        var remoteModFiles = new SyncPathModFiles
        {
            ["BepInEx/plugins"] = new Dictionary<string, ModFile>
            {
                ["BepInEx/plugins/file.dll"] = new ModFile("hash123", Directory: false),
                ["BepInEx/plugins/Scripts"] = new ModFile("", Directory: true),
                ["BepInEx/plugins/config"] = new ModFile("", Directory: true)
            }
        };

        // Act
        var createdDirectories = Sync.GetCreatedDirectories(basePath, syncPaths, localModFiles, remoteModFiles);

        // Assert
        Assert.Equal(2, createdDirectories["BepInEx/plugins"].Count);
        Assert.Contains("BepInEx/plugins/Scripts", createdDirectories["BepInEx/plugins"]);
        Assert.Contains("BepInEx/plugins/config", createdDirectories["BepInEx/plugins"]);
        Assert.DoesNotContain("BepInEx/plugins/file.dll", createdDirectories["BepInEx/plugins"]);
    }

    [Fact]
    public void Directory_Sync_Integration_Test()
    {
        // This test simulates the real-world scenario from the log file where
        // directories like "Scripts" and "config" were being treated as files to download

        // Arrange
        var syncPaths = new List<SyncPath>
        {
            new(Path: "BepInEx/plugins", Name: "Plugins", Enabled: true, Enforced: false)
        };

        var localModFiles = new SyncPathModFiles
        {
            ["BepInEx/plugins"] = new Dictionary<string, ModFile>()
        };

        var remoteModFiles = new SyncPathModFiles
        {
            ["BepInEx/plugins"] = new Dictionary<string, ModFile>
            {
                // Real-world case: UnityExplorer Scripts directory
                ["BepInEx/plugins/sinai-dev-UnityExplorer/Scripts"] = new ModFile("", Directory: true),
                ["BepInEx/plugins/sinai-dev-UnityExplorer/UnityExplorer.BIE5.Mono.dll"] = new ModFile("hash1", Directory: false),

                // Real-world case: QuestTracker config directory
                ["BepInEx/plugins/DrakiaXYZ-QuestTracker/config"] = new ModFile("", Directory: true),
                ["BepInEx/plugins/DrakiaXYZ-QuestTracker/QuestTracker.dll"] = new ModFile("hash2", Directory: false)
            }
        };

        // Act
        var addedFiles = Sync.GetAddedFiles(syncPaths, localModFiles, remoteModFiles);
        var updatedFiles = Sync.GetUpdatedFiles(syncPaths, localModFiles, remoteModFiles);
        var createdDirectories = Sync.GetCreatedDirectories(Directory.GetCurrentDirectory(), syncPaths, localModFiles, remoteModFiles);

        // Assert: Files should only contain actual files, not directories
        var allFilesToDownload = addedFiles["BepInEx/plugins"]
            .Concat(updatedFiles["BepInEx/plugins"])
            .ToList();

        Assert.Equal(2, allFilesToDownload.Count);
        Assert.Contains("BepInEx/plugins/sinai-dev-UnityExplorer/UnityExplorer.BIE5.Mono.dll", allFilesToDownload);
        Assert.Contains("BepInEx/plugins/DrakiaXYZ-QuestTracker/QuestTracker.dll", allFilesToDownload);

        // These should NOT be in files to download
        Assert.DoesNotContain("BepInEx/plugins/sinai-dev-UnityExplorer/Scripts", allFilesToDownload);
        Assert.DoesNotContain("BepInEx/plugins/DrakiaXYZ-QuestTracker/config", allFilesToDownload);

        // Assert: Directories should be in createdDirectories
        Assert.Equal(2, createdDirectories["BepInEx/plugins"].Count);
        Assert.Contains("BepInEx/plugins/sinai-dev-UnityExplorer/Scripts", createdDirectories["BepInEx/plugins"]);
        Assert.Contains("BepInEx/plugins/DrakiaXYZ-QuestTracker/config", createdDirectories["BepInEx/plugins"]);
    }

    [Theory]
    [InlineData("**/*.dll", "BepInEx/plugins/test.dll", true)]
    [InlineData("**/*.dll", "BepInEx/plugins/test.txt", false)]
    [InlineData("**/*.log", "logs/debug.log", true)]
    [InlineData("**/cache/**", "foo/cache/bar.txt", true)]
    [InlineData("**/*.nosync", "mods/test.nosync", true)]
    public void IsExcluded_WithGlobPatterns(string pattern, string path, bool expected)
    {
        List<Regex> exclusions = [Glob.CreateNoEnd(pattern)];
        Assert.Equal(expected, Sync.IsExcluded(exclusions, path));
    }

    [Fact]
    public void IsExcluded_BackslashNormalization()
    {
        // The exclusion pattern uses forward slashes; the path uses backslashes
        List<Regex> exclusions = [Glob.CreateNoEnd("BepInEx/plugins/spt")];
        Assert.True(Sync.IsExcluded(exclusions, @"BepInEx\plugins\spt\core.dll"));
    }

    /// <summary>Game root holding one mod folder, for the removal tests below.</summary>
    private static string GameRootWith(params string[] files)
    {
        string root = Directory.CreateTempSubdirectory("narconet-removal-").FullName;

        foreach (string file in files)
        {
            string full = Path.Combine(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, "contents");
        }

        return root;
    }

    [Fact]
    public void RemoveLocalEntry_DeletesAnOrdinaryFile()
    {
        string root = GameRootWith("BepInEx/plugins/Stray.dll");

        Assert.Equal(Sync.RemovalOutcome.Deleted,
            Sync.RemoveLocalEntry(root, "BepInEx/plugins/Stray.dll", []));
        Assert.False(File.Exists(Path.Combine(root, "BepInEx/plugins/Stray.dll")));
    }

    [Fact]
    public void RemoveLocalEntry_RefusesAnExcludedFile()
    {
        string root = GameRootWith("BepInEx/plugins/SAIN/EditorDefaults.json");
        List<Regex> exclusions = [Glob.CreateNoEnd("BepInEx/plugins/SAIN/EditorDefaults.json")];

        Assert.Equal(Sync.RemovalOutcome.Excluded,
            Sync.RemoveLocalEntry(root, "BepInEx/plugins/SAIN/EditorDefaults.json", exclusions));
        Assert.True(File.Exists(Path.Combine(root, "BepInEx/plugins/SAIN/EditorDefaults.json")));
    }

    [Fact]
    public void RemoveLocalEntry_DeletesAnEmptyDirectory()
    {
        string root = GameRootWith();
        Directory.CreateDirectory(Path.Combine(root, "BepInEx/plugins/Gone"));

        Assert.Equal(Sync.RemovalOutcome.Deleted,
            Sync.RemoveLocalEntry(root, "BepInEx/plugins/Gone", []));
        Assert.False(Directory.Exists(Path.Combine(root, "BepInEx/plugins/Gone")));
    }

    [Fact]
    public void RemoveLocalEntry_LeavesADirectorySomethingHasWrittenTo()
    {
        // A directory is only ever queued for removal while empty, so what is in it now arrived
        // after the comparison — which for a staged update is a whole session later.
        string root = GameRootWith("BepInEx/plugins/SAIN/EditorDefaults.json");

        Assert.Equal(Sync.RemovalOutcome.NotEmpty,
            Sync.RemoveLocalEntry(root, "BepInEx/plugins/SAIN", []));
        Assert.True(File.Exists(Path.Combine(root, "BepInEx/plugins/SAIN/EditorDefaults.json")));
    }

    [Fact]
    public void RemoveLocalEntry_ReportsWhatIsAlreadyGone()
    {
        string root = GameRootWith();

        Assert.Equal(Sync.RemovalOutcome.Missing,
            Sync.RemoveLocalEntry(root, "BepInEx/plugins/NeverThere.dll", []));
    }

    [Fact]
    public async Task RemoveLocalEntry_LeavesNothingToAskAboutAtTheNextStart()
    {
        string root = GameRootWith("BepInEx/plugins/Gone/Gone.dll", "BepInEx/plugins/Gone/assets/deep/a.bundle", "BepInEx/plugins/Kept.dll");

        Sync.RemoveLocalEntry(root, "BepInEx/plugins/Gone/Gone.dll", []);
        Assert.True(File.Exists(Path.Combine(root, "BepInEx/plugins/Gone/assets/deep/a.bundle")));
        Sync.RemoveLocalEntry(root, "BepInEx/plugins/Gone/assets/deep/a.bundle", []);

        var listed = await Sync.HashLocalFiles(root, [new SyncPath("BepInEx/plugins")], [], []);
        Assert.Equal(["BepInEx/plugins/Kept.dll"], listed["BepInEx/plugins"].Keys);
    }

    [Fact]
    public void RemoveLocalEntry_TakesTheFolderAboveAnEmptyOneAlong()
    {
        string root = GameRootWith();
        Directory.CreateDirectory(Path.Combine(root, "BepInEx/plugins/Gone/assets"));

        Sync.RemoveLocalEntry(root, "BepInEx/plugins/Gone/assets", []);

        Assert.False(Directory.Exists(Path.Combine(root, "BepInEx/plugins/Gone")));
    }

    [Theory]
    [InlineData("BepInEx/plugins", "Last.dll")]
    [InlineData("BepInEx/patchers", "Last/Last.dll")]
    [InlineData("SPT_Runtime/user/mods", "Last/Last.dll")]
    public void RemoveLocalEntry_KeepsTheFoldersThatModsGoIn(string folder, string file)
    {
        string root = GameRootWith($"{folder}/{file}");

        Sync.RemoveLocalEntry(root, $"{folder}/{file}", []);

        Assert.True(Directory.Exists(Path.Combine(root, folder)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(root, folder)));
    }
}
