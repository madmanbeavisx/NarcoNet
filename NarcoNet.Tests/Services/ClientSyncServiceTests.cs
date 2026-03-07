using System.Text.RegularExpressions;
using BepInEx.Logging;
using NarcoNet.Models;
using NarcoNet.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

using SyncPathFileList = Dictionary<string, List<string>>;
using SyncPathModFiles = Dictionary<string, Dictionary<string, ModFile>>;

/// <summary>
///     Unit tests for ClientSyncService
/// </summary>
public class ClientSyncServiceTests
{
    private readonly ManualLogSource _logger;
    private readonly ServerModule _server;

    public ClientSyncServiceTests()
    {
        _logger = new ManualLogSource("TestLogger");
        _server = new ServerModule(new Version("1.0.0"));
    }

    [Fact]
    public void AnalyzeModFiles_WithDifferences_OutputsCorrectChanges()
    {
        // Arrange
        var service = new ClientSyncService(_logger, _server);
        var localFiles = new SyncPathModFiles
        {
            ["path1"] = new Dictionary<string, ModFile>
            {
                ["file1.dll"] = new ModFile("hash1", false)
            }
        };
        var remoteFiles = new SyncPathModFiles
        {
            ["path1"] = new Dictionary<string, ModFile>
            {
                ["file1.dll"] = new ModFile("hash2", false), // Updated
                ["file2.dll"] = new ModFile("hash3", false)  // Added
            }
        };
        var previousSync = new SyncPathModFiles();
        var syncPaths = new List<SyncPath>
        {
            new("path1", "Path 1", true, false, false, true)
        };

        // Act
        service.AnalyzeModFiles(
            localFiles,
            remoteFiles,
            previousSync,
            syncPaths,
            out var addedFiles,
            out var updatedFiles,
            out var removedFiles,
            out var createdDirectories
        );

        // Assert
        Assert.Single(addedFiles["path1"]); // file2.dll added
        Assert.Single(updatedFiles["path1"]); // file1.dll updated
        Assert.Empty(removedFiles["path1"]);
        Assert.Empty(createdDirectories["path1"]); // no new directories
    }

    [Fact]
    public void GetUpdateCount_ReturnsCorrectTotal()
    {
        // Arrange
        var service = new ClientSyncService(_logger, _server);
        var addedFiles = new SyncPathFileList { ["path1"] = new List<string> { "file1", "file2" } };
        var updatedFiles = new SyncPathFileList { ["path1"] = new List<string> { "file3" } };
        var removedFiles = new SyncPathFileList { ["path1"] = new List<string> { "file4" } };
        var createdDirs = new SyncPathFileList { ["path1"] = new List<string>() };
        var syncPaths = new List<SyncPath> { new("path1", "Path 1", true, false, false, true) };

        // Act
        var count = service.GetUpdateCount(addedFiles, updatedFiles, removedFiles, createdDirs, syncPaths, true);

        // Assert
        Assert.Equal(4, count); // 2 added + 1 updated + 1 removed
    }

    [Fact]
    public void IsSilentMode_ReturnsTrueForHeadless()
    {
        // Arrange
        var service = new ClientSyncService(_logger, _server);
        var addedFiles = new SyncPathFileList { ["path1"] = new List<string>() };
        var updatedFiles = new SyncPathFileList { ["path1"] = new List<string>() };
        var removedFiles = new SyncPathFileList { ["path1"] = new List<string>() };
        var createdDirs = new SyncPathFileList { ["path1"] = new List<string>() };
        var syncPaths = new List<SyncPath> { new("path1", "Path 1", true, false, false, true) };

        // Act
        var result = service.IsSilentMode(addedFiles, updatedFiles, removedFiles, createdDirs, syncPaths, false, true);

        // Assert
        Assert.True(result);
    }

    [Fact]
    public void IsSilentMode_ReturnsTrueWhenAllPathsSilent()
    {
        // Arrange
        var service = new ClientSyncService(_logger, _server);
        var addedFiles = new SyncPathFileList { ["path1"] = new List<string>() };
        var updatedFiles = new SyncPathFileList { ["path1"] = new List<string>() };
        var removedFiles = new SyncPathFileList { ["path1"] = new List<string>() };
        var createdDirs = new SyncPathFileList { ["path1"] = new List<string>() };
        var syncPaths = new List<SyncPath> { new("path1", "Path 1", true, false, true, true) }; // Silent = true

        // Act
        var result = service.IsSilentMode(addedFiles, updatedFiles, removedFiles, createdDirs, syncPaths, false, false);

        // Assert
        Assert.True(result);
    }

    [Fact]
    public void IsRestartRequired_ReturnsTrueWhenRestartNeeded()
    {
        // Arrange
        var service = new ClientSyncService(_logger, _server);
        var addedFiles = new SyncPathFileList { ["path1"] = new List<string> { "file1" } };
        var updatedFiles = new SyncPathFileList { ["path1"] = new List<string>() };
        var removedFiles = new SyncPathFileList { ["path1"] = new List<string>() };
        var createdDirs = new SyncPathFileList { ["path1"] = new List<string>() };
        var syncPaths = new List<SyncPath> { new("path1", "Path 1", true, false, false, true) }; // RestartRequired = true

        // Act
        var result = service.IsRestartRequired(addedFiles, updatedFiles, removedFiles, createdDirs, syncPaths, false);

        // Assert
        Assert.True(result);
    }

    [Fact]
    public void IsRestartRequired_ReturnsFalseWhenNoRestartNeeded()
    {
        // Arrange
        var service = new ClientSyncService(_logger, _server);
        var addedFiles = new SyncPathFileList { ["path1"] = new List<string>() };
        var updatedFiles = new SyncPathFileList { ["path1"] = new List<string>() };
        var removedFiles = new SyncPathFileList { ["path1"] = new List<string>() };
        var createdDirs = new SyncPathFileList { ["path1"] = new List<string>() };
        var syncPaths = new List<SyncPath> { new("path1", "Path 1", true, false, false, false) }; // RestartRequired = false

        // Act
        var result = service.IsRestartRequired(addedFiles, updatedFiles, removedFiles, createdDirs, syncPaths, false);

        // Assert
        Assert.False(result);
    }

    [Fact]
    public void GetUpdateCount_IncludesCreatedDirectories()
    {
        // Arrange
        var service = new ClientSyncService(_logger, _server);
        var addedFiles = new SyncPathFileList { ["path1"] = new List<string> { "file1" } };
        var updatedFiles = new SyncPathFileList { ["path1"] = new List<string>() };
        var removedFiles = new SyncPathFileList { ["path1"] = new List<string>() };
        var createdDirs = new SyncPathFileList { ["path1"] = new List<string> { "newdir" } };
        var syncPaths = new List<SyncPath> { new("path1", "Path 1", true, false, false, true) };

        // Act
        var count = service.GetUpdateCount(addedFiles, updatedFiles, removedFiles, createdDirs, syncPaths, false);

        // Assert
        Assert.Equal(2, count); // 1 file + 1 directory
    }

    [Fact]
    public async Task IncrementalSync_LocalExclusions_FilterOutExcludedFiles()
    {
        // Arrange
        var service = new ClientSyncService(_logger, _server);
        var syncPaths = new List<SyncPath>
        {
            new("..\\BepInEx\\plugins", "Plugins", true, false, false, true) // Non-enforced
        };
        var changes = new ChangesResponse
        {
            CurrentSequence = 5,
            Changes =
            [
                new FileChangeEntry { SequenceNumber = 1, Operation = "Add", FilePath = "..\\BepInEx\\plugins\\allowed.dll" },
                new FileChangeEntry { SequenceNumber = 2, Operation = "Add", FilePath = "..\\BepInEx\\plugins\\AmandsGraphics.dll" },
                new FileChangeEntry { SequenceNumber = 3, Operation = "Modify", FilePath = "..\\BepInEx\\plugins\\other.dll" },
                new FileChangeEntry { SequenceNumber = 4, Operation = "Delete", FilePath = "..\\BepInEx\\plugins\\AmandsGraphics.dll" }
            ]
        };
        List<Regex> remoteExclusions = [];
        List<Regex> localExclusions = [Glob.CreateNoEnd("../BepInEx/plugins/AmandsGraphics.dll")];

        // Act
        var (added, updated, removed) = await service.ApplyIncrementalChangesAsync(
            changes, syncPaths, new SyncPathModFiles(), remoteExclusions, localExclusions);

        // Assert
        Assert.Single(added["..\\BepInEx\\plugins"]);
        Assert.Contains("..\\BepInEx\\plugins\\allowed.dll", added["..\\BepInEx\\plugins"]);
        Assert.DoesNotContain("..\\BepInEx\\plugins\\AmandsGraphics.dll", added["..\\BepInEx\\plugins"]);

        Assert.Single(updated["..\\BepInEx\\plugins"]);
        Assert.Contains("..\\BepInEx\\plugins\\other.dll", updated["..\\BepInEx\\plugins"]);

        Assert.Empty(removed["..\\BepInEx\\plugins"]); // Delete of excluded file should also be filtered
    }

    [Fact]
    public async Task IncrementalSync_RemoteExclusions_FilterOutExcludedFiles()
    {
        // Arrange
        var service = new ClientSyncService(_logger, _server);
        var syncPaths = new List<SyncPath>
        {
            new("..\\BepInEx\\plugins", "Plugins", true, false, false, true)
        };
        var changes = new ChangesResponse
        {
            CurrentSequence = 3,
            Changes =
            [
                new FileChangeEntry { SequenceNumber = 1, Operation = "Add", FilePath = "..\\BepInEx\\plugins\\allowed.dll" },
                new FileChangeEntry { SequenceNumber = 2, Operation = "Modify", FilePath = "..\\BepInEx\\plugins\\secret.json" }
            ]
        };
        List<Regex> remoteExclusions = [Glob.Create("**/secret.json")];
        List<Regex> localExclusions = [];

        // Act
        var (added, updated, _) = await service.ApplyIncrementalChangesAsync(
            changes, syncPaths, new SyncPathModFiles(), remoteExclusions, localExclusions);

        // Assert
        Assert.Single(added["..\\BepInEx\\plugins"]);
        Assert.Empty(updated["..\\BepInEx\\plugins"]);
    }

    [Fact]
    public async Task IncrementalSync_EnforcedPath_BypassesLocalExclusions()
    {
        // Arrange
        var service = new ClientSyncService(_logger, _server);
        var syncPaths = new List<SyncPath>
        {
            new("..\\BepInEx\\plugins", "Plugins", true, true, false, true) // Enforced = true
        };
        var changes = new ChangesResponse
        {
            CurrentSequence = 2,
            Changes =
            [
                new FileChangeEntry { SequenceNumber = 1, Operation = "Add", FilePath = "..\\BepInEx\\plugins\\AmandsGraphics.dll" },
                new FileChangeEntry { SequenceNumber = 2, Operation = "Add", FilePath = "..\\BepInEx\\plugins\\other.dll" }
            ]
        };
        List<Regex> remoteExclusions = [];
        List<Regex> localExclusions = [Glob.CreateNoEnd("../BepInEx/plugins/AmandsGraphics.dll")];

        // Act
        var (added, _, _) = await service.ApplyIncrementalChangesAsync(
            changes, syncPaths, new SyncPathModFiles(), remoteExclusions, localExclusions);

        // Assert — local exclusion should NOT apply because path is enforced
        Assert.Equal(2, added["..\\BepInEx\\plugins"].Count);
        Assert.Contains("..\\BepInEx\\plugins\\AmandsGraphics.dll", added["..\\BepInEx\\plugins"]);
        Assert.Contains("..\\BepInEx\\plugins\\other.dll", added["..\\BepInEx\\plugins"]);
    }

    [Fact]
    public async Task IncrementalSync_EnforcedPath_StillRespectsRemoteExclusions()
    {
        // Arrange
        var service = new ClientSyncService(_logger, _server);
        var syncPaths = new List<SyncPath>
        {
            new("..\\BepInEx\\plugins", "Plugins", true, true, false, true) // Enforced = true
        };
        var changes = new ChangesResponse
        {
            CurrentSequence = 2,
            Changes =
            [
                new FileChangeEntry { SequenceNumber = 1, Operation = "Add", FilePath = "..\\BepInEx\\plugins\\allowed.dll" },
                new FileChangeEntry { SequenceNumber = 2, Operation = "Add", FilePath = "..\\BepInEx\\plugins\\server-only.dat" }
            ]
        };
        List<Regex> remoteExclusions = [Glob.Create("**/server-only.dat")];
        List<Regex> localExclusions = [];

        // Act
        var (added, _, _) = await service.ApplyIncrementalChangesAsync(
            changes, syncPaths, new SyncPathModFiles(), remoteExclusions, localExclusions);

        // Assert — remote exclusion should still apply even on enforced paths
        Assert.Single(added["..\\BepInEx\\plugins"]);
        Assert.Contains("..\\BepInEx\\plugins\\allowed.dll", added["..\\BepInEx\\plugins"]);
    }

    [Fact]
    public async Task IncrementalSync_NoExclusions_AllChangesApplied()
    {
        // Arrange
        var service = new ClientSyncService(_logger, _server);
        var syncPaths = new List<SyncPath>
        {
            new("..\\BepInEx\\plugins", "Plugins", true, false, false, true)
        };
        var changes = new ChangesResponse
        {
            CurrentSequence = 3,
            Changes =
            [
                new FileChangeEntry { SequenceNumber = 1, Operation = "Add", FilePath = "..\\BepInEx\\plugins\\file1.dll" },
                new FileChangeEntry { SequenceNumber = 2, Operation = "Modify", FilePath = "..\\BepInEx\\plugins\\file2.dll" },
                new FileChangeEntry { SequenceNumber = 3, Operation = "Delete", FilePath = "..\\BepInEx\\plugins\\file3.dll" }
            ]
        };
        List<Regex> remoteExclusions = [];
        List<Regex> localExclusions = [];

        // Act
        var (added, updated, removed) = await service.ApplyIncrementalChangesAsync(
            changes, syncPaths, new SyncPathModFiles(), remoteExclusions, localExclusions);

        // Assert
        Assert.Single(added["..\\BepInEx\\plugins"]);
        Assert.Single(updated["..\\BepInEx\\plugins"]);
        Assert.Single(removed["..\\BepInEx\\plugins"]);
    }

    [Fact]
    public async Task IncrementalSync_LocalFileMatchesRemoteHash_SkipsDownload()
    {
        // Arrange
        var service = new ClientSyncService(_logger, _server);
        var syncPaths = new List<SyncPath>
        {
            new("..\\BepInEx\\plugins", "Plugins", true, false, false, true)
        };
        var changes = new ChangesResponse
        {
            CurrentSequence = 3,
            Changes =
            [
                // Client already has this file with matching hash — should skip
                new FileChangeEntry { SequenceNumber = 1, Operation = "Add", FilePath = "..\\BepInEx\\plugins\\already-have.dll", Hash = "abc123" },
                // Client has this file but hash differs — should download
                new FileChangeEntry { SequenceNumber = 2, Operation = "Modify", FilePath = "..\\BepInEx\\plugins\\outdated.dll", Hash = "new-hash" },
                // Client doesn't have this file — should download
                new FileChangeEntry { SequenceNumber = 3, Operation = "Add", FilePath = "..\\BepInEx\\plugins\\brand-new.dll", Hash = "def456" }
            ]
        };
        var localModFiles = new SyncPathModFiles
        {
            ["..\\BepInEx\\plugins"] = new Dictionary<string, ModFile>
            {
                ["..\\BepInEx\\plugins\\already-have.dll"] = new ModFile("abc123", false),
                ["..\\BepInEx\\plugins\\outdated.dll"] = new ModFile("old-hash", false)
            }
        };
        List<Regex> remoteExclusions = [];
        List<Regex> localExclusions = [];

        // Act
        var (added, updated, _) = await service.ApplyIncrementalChangesAsync(
            changes, syncPaths, localModFiles, remoteExclusions, localExclusions);

        // Assert
        Assert.Single(added["..\\BepInEx\\plugins"]);
        Assert.Contains("..\\BepInEx\\plugins\\brand-new.dll", added["..\\BepInEx\\plugins"]);
        Assert.DoesNotContain("..\\BepInEx\\plugins\\already-have.dll", added["..\\BepInEx\\plugins"]);

        Assert.Single(updated["..\\BepInEx\\plugins"]);
        Assert.Contains("..\\BepInEx\\plugins\\outdated.dll", updated["..\\BepInEx\\plugins"]);
    }
}
